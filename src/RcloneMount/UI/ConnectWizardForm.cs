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
using RcloneMount.Services;

namespace RcloneMount.UI
{
    public enum WizardOutcome { Cancelled, UseFullForm, UseOtherProvider, Finished }

    // One window from "add a server" to a working drive or job, one step at a time. Next works only once a step
    // is complete. Cancel leaves nothing half-made: the account this window made is deleted, one that existed is not.
    public sealed class ConnectWizardForm : Form
    {
        private const int StepCount = 5;
        private const string FtpNote = "FTP often fails behind firewalls and sends passwords unencrypted. If the server offers SSH, use SFTP instead.";

        private readonly ConnectSession session;
        private readonly string[] takenNames;
        // Kept for the folder, goal and review steps.
        private readonly Func<string, string, CancellationToken, Task<IReadOnlyList<string>>> listFolders;
        private readonly Func<JobSpec, CancellationToken, Task<WizardPreviewResult>> preview;
        private readonly string[] freeDriveLetters;
        private readonly WizardStep startStep;
        private readonly string? existingAccount; // made before this window opened: never deleted here

        private readonly Dictionary<WizardStep, Control> pages = new();
        private WizardStep current;
        private readonly bool built;

        // The shell: step header, the step's page, and the buttons.
        private readonly Label lblStep = new() { AutoSize = true, UseMnemonic = false, Margin = Padding.Empty };
        private readonly Label lblTitle = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 2, 0, 0) };
        private readonly TableLayoutPanel header = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
        private readonly Panel body = new() { Dock = DockStyle.Fill, AutoScroll = true };
        private readonly TableLayoutPanel footer = new() { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 5, RowCount = 1 };
        private readonly LinkLabel lnkFullForm = new() { Text = "Use the full form", AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty, UseMnemonic = false };
        private readonly GlyphButton btnBack = new() { Text = "Back" };
        private readonly GlyphButton btnNext = new() { Text = "Next", Primary = true };
        private readonly GlyphButton btnCancel = new() { Text = "Cancel" };

        // Step 1: what kind of server.
        private readonly RadioButton rdoSftp = new() { Text = "A server over SSH (SFTP)", AutoSize = true, Checked = true };
        private readonly RadioButton rdoFtp = new() { Text = "A server over FTP", AutoSize = true };
        private readonly RadioButton rdoCloud = new() { Text = "Cloud storage (Google Drive, Mega, and so on)", AutoSize = true };
        private readonly Label lblFtpNote = new() { AutoSize = true, UseMnemonic = false, Visible = false, Text = FtpNote + " Next opens the full form, where FTP is set up." };
        private readonly List<Label> hints = new(); // grey, wrapping lines under the choices

        // Step 2: sign in.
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
        private readonly Label lblResult = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 4, 0, 4) };
        private readonly TableLayoutPanel keyBox = Row();
        private readonly TextBox txtPublicKey = new()
        {
            Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Public key", Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty,
        };
        private readonly GlyphButton btnCopyKey = new() { Text = "Copy", AccessibleName = "Copy the public key", Anchor = AnchorStyles.Top | AnchorStyles.Left, Margin = new Padding(6, 0, 0, 0) };
        private SshKeyCheck? keyCheck;
        private bool nameTyped, suggesting;

        // A running login test, and the close that takes the account back.
        private Task? signIn;
        private CancellationTokenSource? testCts;
        private bool testing;
        private Task? closing;
        private bool closingStarted, canClose, released;

        public WizardOutcome Outcome { get; private set; } = WizardOutcome.Cancelled;
        public ConnectWizardState State { get; } = new();
        // The account this window made and still holds; after a cancel, set only if deleting it failed.
        public string? CreatedAccount { get; private set; }
        // The user left for the full form with FTP chosen: it can start on FTP.
        public bool FtpChosen => Outcome == WizardOutcome.UseFullForm && rdoFtp.Checked;

        public ConnectWizardForm(IConnectBackend backend, IEnumerable<string> takenNames,
            Func<string, string, CancellationToken, Task<IReadOnlyList<string>>> listFolders,
            Func<JobSpec, CancellationToken, Task<WizardPreviewResult>> preview,
            IEnumerable<string> freeDriveLetters,
            WizardStep startStep = WizardStep.Kind, string? existingAccount = null)
        {
            session = new ConnectSession(backend);
            this.takenNames = takenNames.ToArray();
            this.listFolders = listFolders;
            this.preview = preview;
            this.freeDriveLetters = freeDriveLetters.ToArray();
            this.startStep = startStep;
            this.existingAccount = existingAccount;
            if (existingAccount is not null) State.Account = existingAccount;

            Icon = AppIcon.Get();
            Text = "Add account";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;

            header.Controls.Add(lblStep);
            header.Controls.Add(lblTitle);
            BuildFooter();
            pages[WizardStep.Kind] = BuildKindStep();
            pages[WizardStep.SignIn] = BuildSignInStep();
            foreach (var page in pages.Values)
            {
                page.Visible = false;
                body.Controls.Add(page);
            }
            // Docked from the last added: the footer and header first, the page fills what is left.
            Controls.Add(body);
            Controls.Add(header);
            Controls.Add(footer);

            DialogTheme.Apply(this);
            BackColor = Theme.SurfaceRaised; // the form dialogs' raised surface
            ApplyColours();
            built = true;
            ApplyMetrics();
            ShowSignInRows();
            ShowStep(startStep);
        }

        // ---- shell ----

        private void BuildFooter()
        {
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var i = 0; i < 3; i++) footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(lnkFullForm, 0, 0);
            var buttons = new[] { btnBack, btnNext, btnCancel };
            for (var i = 0; i < buttons.Length; i++)
            {
                buttons[i].AutoSize = true;
                buttons[i].AutoSizeMode = AutoSizeMode.GrowAndShrink;
                buttons[i].Anchor = AnchorStyles.Left;
                buttons[i].Margin = new Padding(8, 0, 0, 0);
                footer.Controls.Add(buttons[i], i + 2, 0);
            }
            footer.Paint += (_, e) => // parts the buttons from the step above them
            {
                using var line = new Pen(Theme.BorderSubtle);
                e.Graphics.DrawLine(line, 0, 0, footer.Width, 0);
            };

            lnkFullForm.LinkClicked += (_, _) => CloseWith(WizardOutcome.UseFullForm);
            btnBack.Click += (_, _) => Back();
            btnNext.Click += (_, _) => Next();
            btnCancel.Click += (_, _) => CloseWith(WizardOutcome.Cancelled);
            AcceptButton = btnNext;
            CancelButton = btnCancel;
            btnCancel.DialogResult = DialogResult.None; // CancelButton sets Cancel: the window closes only after the rollback
        }

        private static string Title(WizardStep step) => step switch
        {
            WizardStep.Kind => "What are you connecting to?",
            WizardStep.SignIn => "Sign in to the server",
            WizardStep.Folder => "Pick the server folder",
            WizardStep.Goal => "What should happen?",
            _ => "Check and finish",
        };

        private void ShowStep(WizardStep step)
        {
            current = step;
            foreach (var (s, page) in pages) page.Visible = s == step;
            lblStep.Text = $"Step {(int)step + 1} of {StepCount}";
            lblTitle.Text = Title(step);
            UpdateButtons();
            if (step == WizardStep.SignIn) ActiveControl = txtHost.Text.Length == 0 ? txtHost : btnTest;
            else if (step == WizardStep.Kind) ActiveControl = rdoSftp.Checked ? rdoSftp : rdoFtp.Checked ? rdoFtp : rdoCloud;
        }

        private void Next()
        {
            if (testing || closingStarted || !State.CanLeave(current, takenNames)) return;
            if (current == WizardStep.Kind && rdoCloud.Checked) CloseWith(WizardOutcome.UseOtherProvider);
            else if (current == WizardStep.Kind && rdoFtp.Checked) CloseWith(WizardOutcome.UseFullForm); // FTP is set up there
            else if (current < WizardStep.Review) ShowStep(current + 1);
        }

        private void Back()
        {
            if (!testing && !closingStarted && current > startStep) ShowStep(current - 1);
        }

        private void UpdateButtons()
        {
            var busy = testing || closingStarted;
            btnNext.Enabled = !busy && State.CanLeave(current, takenNames);
            btnBack.Enabled = !busy && current > startStep;
            btnCancel.Enabled = lnkFullForm.Enabled = !closingStarted;
            foreach (var page in pages.Values) page.Enabled = !busy;
            // Until the login is tested, Enter tests it and Test is the filled button.
            var test = current == WizardStep.SignIn && !State.LoginTested;
            AcceptButton = test ? btnTest : btnNext;
            if (btnTest.Primary != test)
            {
                btnTest.Primary = test;
                btnNext.Primary = !test;
                btnTest.Invalidate();
                btnNext.Invalidate();
            }
        }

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

        private void AddRow(Control? caption, Control field)
        {
            var row = signInGrid.RowCount++;
            signInGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (caption is not null) signInGrid.Controls.Add(caption, 0, row);
            signInGrid.Controls.Add(field, 1, row);
        }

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
            label = new string(label.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.').ToArray());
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
            signIn = TestAsync();
        }

        private async Task TestAsync()
        {
            var (name, host, port) = (State.Account.Trim(), State.Host.Trim(), State.PortText.Trim());
            var values = SftpAccount.Values(host, int.Parse(port, NumberStyles.Integer, CultureInfo.InvariantCulture), State.User.Trim(),
                State.UseKey ? State.KeyFile : null, State.UseKey ? State.Passphrase : null, State.UseKey ? null : State.Password);
            var hadAccount = session.CreatedName is not null;
            using var cts = testCts = new CancellationTokenSource();
            testing = true;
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
                    ShowResult("The server's identity changed since the first connection. Do not continue unless you expect this. "
                        + "Remove the account and add it again to trust the new identity.", Theme.Critical);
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
            lblResult.Text = text;
        }

        // ---- leaving ----

        private void CloseWith(WizardOutcome outcome) => closing ??= CloseAsync(outcome);

        private async Task CloseAsync(WizardOutcome outcome)
        {
            closingStarted = true;
            Outcome = outcome;
            UpdateButtons();
            testCts?.Cancel(); // first: the rollback waits for a running sign-in
            // Out of the WM_CLOSE that may have started this: a Close() inside it is undone by its e.Cancel.
            await Task.Yield();
            if (outcome != WizardOutcome.Finished) await session.RollbackAsync();
            CreatedAccount = session.CreatedName; // still set only if the delete failed
            if (released || IsDisposed) return;
            canClose = true;
            DialogResult = outcome == WizardOutcome.Cancelled ? DialogResult.Cancel : DialogResult.OK;
            Close();
        }

        // The title bar's close and Alt+F4 take the account back first, then close again.
        // Windows shutting down or the app exiting is never held up: the rollback is only tried.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!canClose)
            {
                CloseWith(WizardOutcome.Cancelled);
                if (e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing or CloseReason.ApplicationExitCall)
                {
                    released = true;
                    // The caller can name what may be left behind; a sign-in still running may be making it.
                    CreatedAccount = session.CreatedName ?? (testing ? State.Account.Trim() : null);
                }
                else e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        // ---- look ----

        private static readonly Padding CellMargin = new(0, 4, 0, 4);

        private static Label Caption(string text) =>
            new() { Text = text, AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 12, 4) };

        private static TextBox Field(string name, bool secret = false) =>
            new() { AccessibleName = name, UseSystemPasswordChar = secret, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = CellMargin };

        // A box that takes the width with a button at its right.
        private static TableLayoutPanel Row()
        {
            var row = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = CellMargin,
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            return row;
        }

        private void ApplyColours()
        {
            lblStep.ForeColor = Theme.TextSecondary;
            foreach (var hint in hints) hint.ForeColor = Theme.TextSecondary;
            lblFtpNote.BackColor = Theme.WarnTint;
            lblKeyMessage.ForeColor = Theme.Critical;
            lnkFullForm.LinkColor = lnkFullForm.VisitedLinkColor = Theme.AccentHover;
            lnkFullForm.ActiveLinkColor = Theme.TextPrimary;
            lnkFullForm.DisabledLinkColor = Theme.TextSecondary;
        }

        // Sizes from the font, so the window follows a larger text size and 150 % scale.
        private int Px(int at100) => (int)Math.Round(at100 * Font.Height / 15.0);

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (built) ApplyMetrics();
        }

        private void ApplyMetrics()
        {
            lblTitle.Font = new Font(Font.FontFamily, Font.Size + 3f, FontStyle.Bold);
            header.Padding = new Padding(Px(20), Px(16), Px(20), Px(10));
            body.Padding = new Padding(Px(20), 0, Px(20), Px(8));
            footer.Padding = new Padding(Px(20), Px(10), Px(20), Px(16));
            foreach (var b in new[] { btnBack, btnNext, btnCancel, btnTest }) b.MinimumSize = new Size(Px(90), Px(28));
            foreach (var b in new[] { btnBrowseKey, btnCopyKey }) b.MinimumSize = new Size(0, Px(28));
            txtPort.Width = Px(70);
            txtPublicKey.Height = 3 * Font.Height + Px(8);

            var room = Screen.FromControl(this).WorkingArea.Height - (Height - ClientSize.Height);
            ClientSize = new Size(Px(600), Math.Min(Px(560), room));
            // Room for a scroll bar is kept, so text that wraps never runs under one.
            var content = ClientSize.Width - body.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
            var indent = Px(20); // under the choice's text, past its round button
            foreach (var hint in hints)
            {
                hint.Margin = new Padding(indent, 2, 0, 0);
                hint.MaximumSize = new Size(content - indent, 0);
            }
            lblFtpNote.Margin = new Padding(indent, Px(6), 0, 0);
            lblFtpNote.Padding = new Padding(Px(8), Px(6), Px(8), Px(6));
            lblFtpNote.MaximumSize = new Size(content - indent, 0);
            var captions = signInGrid.Controls.OfType<Label>().Where(l => signInGrid.GetColumn(l) == 0);
            var fieldWidth = content - captions.Max(l => l.PreferredWidth + l.Margin.Horizontal);
            lblKeyMessage.MaximumSize = lblResult.MaximumSize = new Size(fieldWidth, 0);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    public enum WizardOutcome { Cancelled, UseFullForm, UseOtherProvider, Finished }

    // One window from "add a server" to a working drive or job, one step at a time. Next works only once a step
    // is complete. Cancel leaves nothing half-made: the account this window made is deleted, one that existed is not.
    public sealed partial class ConnectWizardForm : Form
    {
        private const int StepCount = 5;

        private readonly ConnectSession session;
        private readonly string[] takenNames;
        // For the folder, goal and review steps: an account's folders (account, path), the dry run, the free letters ("X:").
        private readonly Func<string, string, CancellationToken, Task<IReadOnlyList<string>>> listFolders;
        private readonly Func<JobSpec, CancellationToken, Task<WizardPreviewResult>> preview;
        private readonly string[] freeDriveLetters;
        private readonly WizardStep startStep;
        private readonly string? existingAccount; // made before this window opened: never deleted here
        private readonly bool pinIgnored; // rclone before 1.75: the server's identity is not remembered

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

        // The close that takes the account back.
        private Task? closing;
        private bool closingStarted, canClose, released;

        public WizardOutcome Outcome { get; private set; } = WizardOutcome.Cancelled;
        public ConnectWizardState State { get; } = new();
        // The account this window made and still holds. After any close but Finished, set only if deleting it failed.
        public string? CreatedAccount { get; private set; }
        // The user left for the full form with FTP chosen: it can start on FTP.
        public bool FtpChosen => Outcome == WizardOutcome.UseFullForm && rdoFtp.Checked;

        public ConnectWizardForm(IConnectBackend backend, IEnumerable<string> takenNames,
            Func<string, string, CancellationToken, Task<IReadOnlyList<string>>> listFolders,
            Func<JobSpec, CancellationToken, Task<WizardPreviewResult>> preview,
            IEnumerable<string> freeDriveLetters,
            WizardStep startStep = WizardStep.Kind, string? existingAccount = null, string? rcloneVersion = null)
        {
            session = new ConnectSession(backend);
            this.takenNames = takenNames.ToArray();
            this.listFolders = listFolders;
            this.preview = preview;
            this.freeDriveLetters = freeDriveLetters.ToArray();
            this.startStep = startStep;
            this.existingAccount = existingAccount;
            pinIgnored = SftpAccount.IgnoresHostKeyPin(rcloneVersion);
            if (existingAccount is not null) State.Account = existingAccount;
            lnkFullForm.Visible = existingAccount is null; // the full form would start a second account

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
            pages[WizardStep.Folder] = BuildFolderStep();
            pages[WizardStep.Goal] = BuildGoalStep();
            pages[WizardStep.Review] = BuildReviewStep();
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

        private string Account() => State.Account.Trim(); // as the sign-in made it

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
            btnNext.Text = "Next";
            if (step == WizardStep.Review) StartReview();
            UpdateButtons();
            Control focus = step switch
            {
                WizardStep.Kind => rdoSftp.Checked ? rdoSftp : rdoFtp.Checked ? rdoFtp : rdoCloud,
                WizardStep.SignIn => txtHost.Text.Length == 0 ? txtHost : btnTest,
                WizardStep.Folder => btnBrowseServer,
                WizardStep.Goal => rdoDrive.Checked ? rdoDrive : rdoCopy.Checked ? rdoCopy : rdoSync,
                _ => State.Goal == WizardGoal.Drive ? btnNext : txtJobName,
            };
            if (focus.Enabled) ActiveControl = focus;
        }

        private void Next()
        {
            if (testing || previewing || closingStarted || !State.CanLeave(current, takenNames)) return;
            if (current == WizardStep.Kind && rdoCloud.Checked) CloseWith(WizardOutcome.UseOtherProvider);
            else if (current == WizardStep.Kind && rdoFtp.Checked) CloseWith(WizardOutcome.UseFullForm); // FTP is set up there
            else if (current == WizardStep.Review) { if (reviewReady) Finish(); }
            else if (current == WizardStep.Goal && State.Goal != WizardGoal.Drive && State.LocalFolderError is { } missing) ShowGoalError(missing);
            else
            {
                if (current == WizardStep.Goal) ShowGoalError(null); // CanLeave passed: a missing-folder message is stale
                ShowStep(current + 1);
            }
        }

        private void Back()
        {
            if (testing || closingStarted || current <= startStep) return;
            StopPreview(); // Back also stops a check of what will change
            ShowStep(current - 1);
        }

        private void UpdateButtons()
        {
            var busy = testing || closingStarted;
            btnNext.Enabled = !busy && !previewing && State.CanLeave(current, takenNames) && (current != WizardStep.Review || reviewReady);
            btnBack.Enabled = !busy && current > startStep;
            btnCancel.Enabled = lnkFullForm.Enabled = !closingStarted;
            foreach (var page in pages.Values) page.Enabled = !busy;
            // Until the login is tested, Enter tests it and Test is the filled button.
            var test = current == WizardStep.SignIn && !State.LoginTested;
            // A review that deletes files takes a click on the button: a stray Enter does not finish it.
            AcceptButton = test ? btnTest : current == WizardStep.Review && previewDeletes ? null : btnNext;
            if (btnTest.Primary != test)
            {
                btnTest.Primary = test;
                btnNext.Primary = !test;
                btnTest.Invalidate();
                btnNext.Invalidate();
            }
        }

        // ---- leaving ----

        private void CloseWith(WizardOutcome outcome, bool yield = true) => closing ??= CloseAsync(outcome, yield);

        private async Task CloseAsync(WizardOutcome outcome, bool yield)
        {
            closingStarted = true;
            Outcome = outcome;
            UpdateButtons();
            testCts?.Cancel(); // first: the rollback waits for a running sign-in
            previewCts?.Cancel();
            // Out of the WM_CLOSE that may have started this: a Close() inside it is undone by its e.Cancel.
            // An exit does not wait: the process may end before the next message.
            if (yield) await Task.Yield();
            if (outcome != WizardOutcome.Finished) await session.RollbackAsync();
            CreatedAccount = session.CreatedName; // still set only if the delete failed
            if (released || IsDisposed) return;
            canClose = true;
            DialogResult = outcome == WizardOutcome.Cancelled ? DialogResult.Cancel : DialogResult.OK;
            Close();
        }

        // The title bar's close and Alt+F4 take the account back first, then close again.
        // Windows shutting down or the app exiting is never held up: the rollback is only tried, and starts at once.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!canClose)
            {
                var exit = e.CloseReason is CloseReason.WindowsShutDown or CloseReason.TaskManagerClosing or CloseReason.ApplicationExitCall;
                if (exit) released = true; // before the rollback: one that ends at once must not close inside this close
                CloseWith(WizardOutcome.Cancelled, yield: !exit);
                // The caller can name what may be left behind; a sign-in still running may be making it.
                if (exit) CreatedAccount = session.CreatedName ?? (testing ? State.Account.Trim() : null);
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

        // A page of one column: lines of text, choices and grids, one under another.
        private static TableLayoutPanel Stack(params Control[] items)
        {
            var stack = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            stack.Controls.AddRange(items);
            return stack;
        }

        // Captions on the left, fields taking the rest of the page's width.
        private static TableLayoutPanel Grid()
        {
            var grid = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return grid;
        }

        private static void AddRow(TableLayoutPanel grid, Control? caption, Control field)
        {
            var row = grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (caption is not null) grid.Controls.Add(caption, 0, row);
            grid.Controls.Add(field, 1, row);
        }

        // A line of text as wide as the page, wrapping.
        private static Label Line(string text = "", bool visible = true) =>
            new() { Text = text, AutoSize = true, UseMnemonic = false, Visible = visible, Margin = new Padding(0, 4, 0, 4) };

        private void ApplyColours()
        {
            lblStep.ForeColor = Theme.TextSecondary;
            foreach (var hint in hints) hint.ForeColor = Theme.TextSecondary;
            lblFtpNote.BackColor = lblOldRclone.BackColor = Theme.WarnTint;
            lblKeyMessage.ForeColor = Theme.Critical;
            lblGoalError.ForeColor = lblDeleteNotice.ForeColor = Theme.Critical;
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
            foreach (var b in new[] { btnBrowseKey, btnCopyKey, btnBrowseServer, btnBrowseLocal }) b.MinimumSize = new Size(0, Px(28));
            cbDriveLetter.Size = new Size(Px(120), Font.Height + Px(10));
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
            lblKeyMessage.MaximumSize = lblResult.MaximumSize = lblOldRclone.MaximumSize = new Size(fieldWidth, 0);
            lblOldRclone.Padding = lblFtpNote.Padding;
            foreach (var line in new[] { lblFolderNote, lblGoalError, lblSummary, lblPreview, lblDeleteNotice, lblSyncWarning })
                line.MaximumSize = new Size(content, 0);
        }
    }
}

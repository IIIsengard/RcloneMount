using System;
using System.IO;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    // Step 4: what should happen. A drive, or an upload from a folder on this PC; nothing is downloaded here.
    public sealed partial class ConnectWizardForm
    {
        private readonly RadioButton rdoDrive = new() { Text = "Open as a drive", AutoSize = true, Checked = true };
        private readonly RadioButton rdoCopy = new() { Text = "Copy a folder to the server once", AutoSize = true };
        private readonly RadioButton rdoSync = new() { Text = "Keep a folder on the server in sync with this PC", AutoSize = true };
        private readonly Label lblDriveLetterCaption = Caption("Drive letter");
        private readonly ThemedDropDown cbDriveLetter = new() { AccessibleName = "Drive letter", Anchor = AnchorStyles.Left, Margin = CellMargin };
        private readonly Label lblLocalFolderCaption = Caption("Folder on this PC");
        private readonly TextBox txtLocalFolder = Field("Folder on this PC");
        private readonly GlyphButton btnBrowseLocal = new() { Text = "Browse…", AccessibleName = "Browse for the folder on this PC", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(6, 0, 0, 0) };
        private readonly TableLayoutPanel localRow = Row();
        private readonly Label lblGoalError = Line(visible: false);
        // The native folder dialog cannot be driven from a test, so a test answers it here.
        private Func<FolderBrowserDialog, IWin32Window, DialogResult> showFolderDialog = (dialog, owner) => dialog.ShowDialog(owner);

        private Control BuildGoalStep()
        {
            localRow.Controls.Add(txtLocalFolder, 0, 0);
            localRow.Controls.Add(btnBrowseLocal, 1, 0);
            txtLocalFolder.Margin = Padding.Empty;
            foreach (var letter in freeDriveLetters) cbDriveLetter.AddItem(letter);
            if (cbDriveLetter.Items.Count > 0) cbDriveLetter.SelectedIndex = 0;
            var details = Grid();
            details.Margin = new Padding(0, 12, 0, 0);
            AddRow(details, lblDriveLetterCaption, cbDriveLetter);
            AddRow(details, lblLocalFolderCaption, localRow);

            foreach (var choice in new[] { rdoDrive, rdoCopy, rdoSync })
            {
                choice.Margin = new Padding(0, 8, 0, 0);
                choice.CheckedChanged += (_, _) => GoalChanged();
            }
            cbDriveLetter.SelectedIndexChanged += (_, _) => GoalChanged();
            txtLocalFolder.TextChanged += (_, _) => GoalChanged();
            btnBrowseLocal.Click += (_, _) => BrowseLocal();
            GoalChanged();
            return Stack(
                rdoDrive, Hint("The server folder shows in File Explorer as a drive letter, and nothing is copied ahead of time."),
                rdoCopy, Hint("Uploads the files from a folder on this PC, and deletes nothing on the server."),
                rdoSync, Hint("Makes the server folder match a folder on this PC, so files that are only on the server are deleted."),
                details, lblGoalError);
        }

        // Every change on this step: the state follows, and the one problem that stops Next is named.
        private void GoalChanged()
        {
            State.Goal = rdoDrive.Checked ? WizardGoal.Drive : rdoCopy.Checked ? WizardGoal.CopyOnce : WizardGoal.KeepInSync;
            State.DriveLetter = cbDriveLetter.SelectedText;
            State.LocalFolder = txtLocalFolder.Text.Trim().Trim('"'); // Explorer's "Copy as path" adds quotes
            var drive = State.Goal == WizardGoal.Drive;
            lblDriveLetterCaption.Visible = cbDriveLetter.Visible = drive;
            lblLocalFolderCaption.Visible = localRow.Visible = !drive;
            var error = drive
                ? (cbDriveLetter.Items.Count == 0 ? "No drive letter is free. Disconnect a drive first." : null)
                : State.FolderError ?? (State.LocalFolder.Length > 0 ? State.LocalPathError : null);
            ShowGoalError(error);
            UpdateButtons();
        }

        private void ShowGoalError(string? error)
        {
            lblGoalError.Text = error ?? "";
            lblGoalError.Visible = error is not null;
        }

        private void BrowseLocal()
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "Choose the folder on this PC",
                UseDescriptionForTitle = true,
                InitialDirectory = Directory.Exists(State.LocalFolder) ? State.LocalFolder : "",
            };
            if (showFolderDialog(dlg, this) != DialogResult.OK || closingStarted) return;
            txtLocalFolder.Text = dlg.SelectedPath;
            if (State.FolderError is null) ShowGoalError(State.LocalFolderError); // also clears one the same path left
        }
    }
}

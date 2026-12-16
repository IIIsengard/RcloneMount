using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using RcloneMount.Models;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    // Step 5: a dry run shows what the upload will change, and the button says what it does.
    public sealed partial class ConnectWizardForm
    {
        private const int MaxJobName = 60;

        private readonly Label lblSummary = Line();
        private readonly Label lblPreview = Line(visible: false);
        private readonly Label lblDeleteNotice = Line(visible: false);
        private readonly Label lblSyncWarning = Line(visible: false);
        private readonly Label lblJobNameCaption = Caption("Job name");
        private readonly TextBox txtJobName = Field("Job name");
        private string suggestedJobName = "";

        // The dry run now running, and the upload it checked.
        private Task? previewRun;
        private CancellationTokenSource? previewCts;
        private bool previewing, reviewReady, previewDeletes;
        private JobSpec? previewed;

        // Set by Finish: an upload to start and save as a job, or a drive to add. All null after a cancel.
        public JobSpec? ResultJob { get; private set; }
        public TransferJob? ResultSavedJob { get; private set; }
        public Mount? ResultMount { get; private set; }

        private Control BuildReviewStep()
        {
            // Read out when the dry run ends: the result shows away from the focus.
            lblPreview.LiveSetting = lblDeleteNotice.LiveSetting = AutomationLiveSetting.Polite;
            var grid = Grid();
            grid.Margin = new Padding(0, 8, 0, 0);
            AddRow(grid, lblJobNameCaption, txtJobName);
            return Stack(lblSummary, lblPreview, lblDeleteNotice, lblSyncWarning, grid);
        }

        private string Where() => State.ServerFolder is { Length: > 0 } folder ? $"{folder} on {Account()}" : $"the home folder on {Account()}";

        // On every arrival: what the earlier steps chose may have changed.
        private void StartReview()
        {
            StopPreview();
            reviewReady = previewDeletes = false;
            previewed = null;
            lblDeleteNotice.Visible = lblSyncWarning.Visible = false;
            lblDeleteNotice.Text = ""; // the same counts again must still change it, or it is not read out
            ShowPreview("", Theme.TextSecondary);
            var goal = State.Goal ?? WizardGoal.Drive;
            lblJobNameCaption.Visible = txtJobName.Visible = goal != WizardGoal.Drive;
            lblSummary.Text = goal switch
            {
                WizardGoal.Drive => $"Drive {State.DriveLetter} in File Explorer opens {Where()}. Nothing is copied ahead of time.",
                WizardGoal.CopyOnce => $"Uploads new and changed files from {State.LocalFolder} to {Where()}. Nothing on the server is deleted.",
                _ => $"Makes {Where()} match {State.LocalFolder}. Files that are only on the server are deleted.",
            };
            if (goal == WizardGoal.Drive)
            {
                btnNext.Text = WizardPreview.ButtonText(goal, 0, 0, State.DriveLetter);
                reviewReady = true;
                return;
            }

            var suggested = "Upload to " + Account();
            suggested = suggested.Length <= MaxJobName ? suggested : suggested[..MaxJobName].TrimEnd();
            if (txtJobName.Text.Trim().Length == 0 || txtJobName.Text == suggestedJobName) txtJobName.Text = suggested;
            suggestedJobName = suggested;

            previewRun = PreviewAsync(goal, new JobSpec
            {
                Operation = goal == WizardGoal.KeepInSync ? TransferOperation.Sync : TransferOperation.Copy,
                SourceRemote = "", // this PC
                SourcePath = State.LocalFolder,
                DestRemote = Account(),
                DestPath = State.ServerFolder ?? "",
                DryRun = true,
            });
        }

        private async Task PreviewAsync(WizardGoal goal, JobSpec spec)
        {
            using var cts = previewCts = new CancellationTokenSource();
            previewing = true;
            ShowPreview("Checking what will change…", Theme.TextSecondary);
            try
            {
                var found = await preview(spec, cts.Token);
                if (cts.IsCancellationRequested || closingStarted) return; // Back or Cancel: it no longer applies
                var deletes = Math.Max(0, found.Deletes);
                var folders = Math.Max(0, found.FolderDeletes);
                var removes = deletes + folders > 0;
                btnNext.Text = WizardPreview.ButtonText(goal, Math.Max(0, found.Total - deletes - folders), deletes, "", folders);
                lblDeleteNotice.Visible = removes; // shown first: a hidden label is not read out
                lblDeleteNotice.Text = WizardPreview.DeleteNotice(deletes, folders) ?? "";
                // The job window's sync warning, said here before anything is deleted.
                lblSyncWarning.Text = $"Sync will DELETE {(deletes == 0 ? "folders" : "files")} at {spec.DestSpec} that don't exist at the source.";
                lblSyncWarning.Visible = removes && goal == WizardGoal.KeepInSync;
                ShowPreview(found.Total == 0 ? "Nothing to upload: the server already has these files." : "", Theme.TextSecondary);
                previewed = spec;
                previewDeletes = removes;
                reviewReady = true;
            }
            catch (Exception ex)
            {
                if (cts.IsCancellationRequested || closingStarted) return;
                ShowPreview($"Could not check what will change: {TransferCard.SafeError(FirstLine(ex.Message), 150)}\n"
                    + "Press Back, then Next, to try again.", Theme.Critical);
            }
            finally
            {
                if (previewCts == cts)
                {
                    previewCts = null;
                    previewing = false;
                }
                if (!closingStarted) UpdateButtons();
            }
        }

        private void StopPreview()
        {
            previewCts?.Cancel();
            previewCts = null;
            previewing = false;
        }

        private void ShowPreview(string text, Color colour)
        {
            lblPreview.ForeColor = colour;
            lblPreview.Visible = text.Length > 0; // shown first: a hidden label is not read out
            lblPreview.Text = text;
        }

        private void Finish()
        {
            if (State.Goal == WizardGoal.Drive)
                ResultMount = new Mount { RemoteName = Account(), RemotePath = State.ServerFolder ?? "", DriveLetter = State.DriveLetter, AutoMount = false };
            else if (previewed is { } spec)
            {
                State.JobName = txtJobName.Text.Trim().Length > 0 ? txtJobName.Text.Trim() : suggestedJobName;
                ResultJob = spec with { DryRun = false }; // the upload the preview checked
                ResultSavedJob = new TransferJob
                {
                    Name = State.JobName, Operation = spec.Operation.ToString(),
                    SourceRemote = "", SourcePath = spec.SourcePath, DestRemote = spec.DestRemote, DestPath = spec.DestPath, DryRun = false,
                };
            }
            else return;
            session.Keep(); // finished: nothing is taken back any more
            CloseWith(WizardOutcome.Finished);
        }
    }
}

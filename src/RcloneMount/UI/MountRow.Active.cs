using System;
using System.Windows.Forms;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    // One file moving through a drive letter. Named MountActivityRow (in a file suffixed with .Active)
    // to avoid colliding with the mount-tab MountRow.
    //
    // - Keep a copy : opens the transfer dialog to copy the file to this PC, so it is fetched once
    //   instead of being re-read from the account every time something opens it.
    // - Unmount     : the coarse-but-honest cancel. Confirmed by the caller.
    public sealed class MountActivityRow : TransferCard
    {
        public TransferInfo Transfer { get; private set; } = new();

        public event EventHandler? UnmountRequested;
        public event EventHandler? CopyLocallyRequested;

        private readonly Button btnCopyLocal;
        private readonly Button btnUnmount;

        public MountActivityRow()
        {
            btnCopyLocal = AddButton("Keep a copy on this PC…", () => CopyLocallyRequested?.Invoke(this, EventArgs.Empty));
            btnUnmount = AddButton("Unmount", () => UnmountRequested?.Invoke(this, EventArgs.Empty));
        }

        public void Bind(TransferInfo t)
        {
            Transfer = t;
            var file = string.IsNullOrEmpty(t.FileName) ? "(unnamed)" : t.FileName;
            var name = file[(file.LastIndexOf('/') + 1)..];
            lblName.Text = $"{t.DriveLetter} is {(t.IsUpload ? "uploading" : "reading")} {name}";
            lblRoute.Text = $"{t.RemoteName} / {file}";
            SetTile(Glyphs.Transfers, Theme.AccentTint, Theme.Accent);
            SetProgress(t.TransferredBytes, t.TotalBytes);
            lblStatus.Text = Moving(t.TransferredBytes, t.TotalBytes, t.BytesPerSecond) + TimeLeft(t.EtaSeconds);
            lblStatus.ForeColor = Theme.TextSecondary;

            btnCopyLocal.Visible = !t.IsUpload;
            btnCopyLocal.AccessibleName = $"Keep a copy of {name} on this PC";
            btnUnmount.AccessibleName = $"Unmount {t.DriveLetter}";
            LayoutCard();
        }
    }
}

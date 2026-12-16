using System.Windows.Forms;

namespace RcloneMount.UI
{
    // Step 3: the folder on the server, picked by browsing to it.
    public sealed partial class ConnectWizardForm
    {
        private readonly Label lblFolderNote = Line("Choose the folder on the server this will use.");
        private readonly TextBox txtServerFolder = new() { ReadOnly = true, AccessibleName = "Server folder", Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        private readonly GlyphButton btnBrowseServer = new() { Text = "Browse the server…", AccessibleName = "Browse the folders on the server", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(6, 0, 0, 0) };

        private Control BuildFolderStep()
        {
            var row = Row();
            row.Controls.Add(txtServerFolder, 0, 0);
            row.Controls.Add(btnBrowseServer, 1, 0);
            var grid = Grid();
            AddRow(grid, Caption("Server folder"), row);
            btnBrowseServer.Click += (_, _) => BrowseServer();
            return Stack(lblFolderNote, grid);
        }

        private void BrowseServer()
        {
            var account = Account();
            using var dlg = new RemoteFolderDialog(account, "", (path, ct) => listFolders(account, path, ct));
            if (dlg.ShowDialog(this) != DialogResult.OK || closingStarted) return;
            State.ServerFolder = dlg.SelectedPath; // "" is the home folder
            txtServerFolder.Text = dlg.SelectedPath.Length == 0 ? "Home folder" : dlg.SelectedPath;
            GoalChanged(); // a sync into home is refused on the next step
        }
    }
}

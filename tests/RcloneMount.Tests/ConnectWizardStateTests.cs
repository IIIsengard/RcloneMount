using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount.Tests;

public class ConnectWizardStateTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("wizstate").FullName;
    private static readonly string[] None = [];

    public void Dispose() { try { Directory.Delete(dir, true); } catch { /* best effort */ } }

    private string KeyFile(string name, string text)
    {
        var p = Path.Combine(dir, name);
        File.WriteAllText(p, text);
        return p;
    }

    private ConnectWizardState SignedIn(string key = "", bool tested = true) => new()
    {
        Account = "portal3", Host = "example.com", User = "bob", Password = "pw",
        UseKey = key.Length > 0, KeyFile = key, LoginTested = tested,
    };

    [Theory]
    [InlineData(WizardGoal.Drive, 0, 0, "X:", "Connect drive X:")]
    [InlineData(WizardGoal.CopyOnce, 0, 0, "", "Save job")]
    [InlineData(WizardGoal.KeepInSync, 0, 0, "", "Save job")]
    [InlineData(WizardGoal.CopyOnce, 7, 0, "", "Upload 7 files")]
    [InlineData(WizardGoal.CopyOnce, 1, 0, "", "Upload 1 file")]
    [InlineData(WizardGoal.KeepInSync, 7, 2, "", "Upload 7 files, delete 2")]
    [InlineData(WizardGoal.KeepInSync, 1, 1, "", "Upload 1 file, delete 1")]
    [InlineData(WizardGoal.KeepInSync, 0, 2, "", "Delete 2 files")]
    [InlineData(WizardGoal.KeepInSync, 0, 1, "", "Delete 1 file")]
    public void ButtonText_FollowsThePreview(WizardGoal goal, int up, int del, string letter, string expected) =>
        Assert.Equal(expected, WizardPreview.ButtonText(goal, up, del, letter));

    [Fact]
    public void DeleteNotice_NullForZero_PluralRuleOtherwise()
    {
        Assert.Null(WizardPreview.DeleteNotice(0));
        Assert.Equal("1 file on the server will be deleted", WizardPreview.DeleteNotice(1));
        Assert.Equal("2 files on the server will be deleted", WizardPreview.DeleteNotice(2));
    }

    [Fact]
    public void FromDryRun_CountsUploadsAndDeletes_AndFolderRemovalsApart()
    {
        Assert.Equal(new WizardPreviewResult(0, 0), WizardPreview.FromDryRun(null));
        Assert.Equal(new WizardPreviewResult(0, 0), WizardPreview.FromDryRun(Array.Empty<DryRunAction>()));
        Assert.Equal(new WizardPreviewResult(1, 0), WizardPreview.FromDryRun(new[] { new DryRunAction("copy", "a.html", "") }));
        // rclone v1.76.1's words for a sync's dry run.
        Assert.Equal(new WizardPreviewResult(4, 2, 1), WizardPreview.FromDryRun(new[]
        {
            new DryRunAction("copy", "a.html", "1 KiB"),
            new DryRunAction("delete", "old.html", ""),
            new DryRunAction("Delete", "older.html", ""), // any case
            new DryRunAction("update modification time", "b.css", "size 2"), // the file is there: only its date changes
            new DryRunAction("set directory modification time", "sub", ""),
            new DryRunAction("make directory", "new", ""),
            new DryRunAction("remove directory", "old", ""),
        }));
        // Only an empty folder goes: nothing is uploaded, and the removal is not hidden.
        Assert.Equal(new WizardPreviewResult(1, 0, 1), WizardPreview.FromDryRun(new[]
        {
            new DryRunAction("update modification time", "a.txt", "size 2"),
            new DryRunAction("set directory modification time", "sub", "size 0"),
            new DryRunAction("remove directory", "emptydir", ""),
        }));
        // A word this app does not know is counted as a change, never as nothing.
        Assert.Equal(new WizardPreviewResult(2, 0), WizardPreview.FromDryRun(new[] { new DryRunAction("deleted", "x", ""), new DryRunAction("move", "y", "") }));
    }

    [Theory]
    [InlineData(0, 0, 1, "Delete 1 folder")]
    [InlineData(0, 0, 2, "Delete 2 folders")]
    [InlineData(3, 0, 1, "Upload 3 files, delete 1 folder")]
    [InlineData(3, 2, 1, "Upload 3 files, delete 2")] // emptied folders go with their files
    [InlineData(0, 2, 2, "Delete 2 files")]
    public void ButtonText_NamesFolders_WhenOnlyFoldersAreDeleted(int up, int del, int folders, string expected) =>
        Assert.Equal(expected, WizardPreview.ButtonText(WizardGoal.KeepInSync, up, del, "", folders));

    [Fact]
    public void DeleteNotice_NamesFolders_WhenOnlyFoldersAreDeleted()
    {
        Assert.Equal("1 folder on the server will be deleted", WizardPreview.DeleteNotice(0, 1));
        Assert.Equal("2 folders on the server will be deleted", WizardPreview.DeleteNotice(0, 2));
        Assert.Equal("2 files on the server will be deleted", WizardPreview.DeleteNotice(2, 1));
        Assert.Null(WizardPreview.DeleteNotice(0, 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("q")]
    [InlineData("Portal3")]
    [InlineData(" portal3 ")]
    [InlineData("a:b")]
    [InlineData("a/b")]
    public void NameError_Refuses(string name) =>
        Assert.NotNull(new ConnectWizardState { Account = name }.NameError(["portal3"]));

    [Theory]
    [InlineData("portal3")]
    [InlineData("My Server_1-b.c")]
    public void NameError_AcceptsAFreeName(string name) =>
        Assert.Null(new ConnectWizardState { Account = name }.NameError(["other"]));

    [Fact]
    public void NameError_RefusesMoreThan64Characters()
    {
        Assert.Null(new ConnectWizardState { Account = new string('a', 64) }.NameError(None));
        Assert.NotNull(new ConnectWizardState { Account = new string('a', 65) }.NameError(None));
    }

    [Fact]
    public void NameError_NullAccountIsEmpty() =>
        Assert.NotNull(new ConnectWizardState().NameError(None));

    // rclone would read the name as a flag.
    [Theory]
    [InlineData("-x")]
    [InlineData(" --1")]
    public void NameError_RefusesALeadingDash(string name) =>
        Assert.Equal("The name cannot start with -.", new ConnectWizardState { Account = name }.NameError(None));

    [Theory]
    [InlineData("", true)]
    [InlineData("/", true)]
    [InlineData(null, true)]
    [InlineData("/public_html/site", false)]
    public void FolderError_OnlyForSyncIntoHome(string? folder, bool refused)
    {
        var s = new ConnectWizardState { Goal = WizardGoal.KeepInSync, ServerFolder = folder };
        Assert.Equal(refused, s.FolderError != null);
        if (refused) Assert.Equal("Pick a folder on the server. Syncing into the home folder can delete other files there.", s.FolderError);
    }

    // Every way of writing the home folder, and the folders above it, is refused for a sync.
    [Theory]
    [InlineData(" ")]
    [InlineData("//")]
    [InlineData(".")]
    [InlineData("/.")]
    [InlineData("./")]
    [InlineData("~")]
    [InlineData("~/")]
    [InlineData(" / ")]
    [InlineData("site/..")]
    [InlineData("../..")]
    public void FolderError_RefusesEverySpellingOfHome(string folder) =>
        Assert.NotNull(new ConnectWizardState { Goal = WizardGoal.KeepInSync, ServerFolder = folder }.FolderError);

    [Theory]
    [InlineData("public_html")]
    [InlineData("~/site")]
    [InlineData("./site")]
    [InlineData("site/~")]
    [InlineData("../../var/www")]
    public void FolderError_AcceptsAFolderInsideOrBesideHome(string folder) =>
        Assert.Null(new ConnectWizardState { Goal = WizardGoal.KeepInSync, ServerFolder = folder }.FolderError);

    [Fact]
    public void CanLeave_Goal_RefusesALocalFolderThatIsNotAFullPath()
    {
        Assert.True(Directory.Exists(".")); // a relative path that exists: read against whatever folder the app runs in
        var drive = Path.GetPathRoot(dir)!.TrimEnd('\\') + Path.GetFileName(dir); // "C:name": relative to that drive's current folder
        foreach (var goal in new[] { WizardGoal.CopyOnce, WizardGoal.KeepInSync })
            foreach (var relative in new[] { ".", "..", drive })
            {
                var s = new ConnectWizardState { Goal = goal, ServerFolder = "site", LocalFolder = relative };
                Assert.False(s.CanLeave(WizardStep.Goal, None), $"{goal} {relative}");
                Assert.Equal("Enter the folder's full path, or use Browse.", s.LocalFolderError);
            }
    }

    [Fact]
    public void LocalFolderError_SaysWhatIsMissing()
    {
        Assert.Equal("Choose the folder on this PC.", new ConnectWizardState { LocalFolder = " " }.LocalFolderError);
        Assert.Equal("This folder does not exist on this PC.", new ConnectWizardState { LocalFolder = Path.Combine(dir, "gone") }.LocalFolderError);
        Assert.Null(new ConnectWizardState { LocalFolder = dir }.LocalFolderError);
    }

    [Theory]
    [InlineData(WizardGoal.CopyOnce)]
    [InlineData(WizardGoal.Drive)]
    public void FolderError_NullForCopyAndDrive(WizardGoal goal) =>
        Assert.Null(new ConnectWizardState { Goal = goal, ServerFolder = "" }.FolderError);

    [Fact]
    public void CanLeave_SignIn_NeedsTheLoginTested()
    {
        Assert.False(SignedIn(tested: false).CanLeave(WizardStep.SignIn, None));
        var s = SignedIn();
        Assert.True(s.CanLeave(WizardStep.SignIn, None));
        s.Invalidate();
        Assert.False(s.LoginTested);
        Assert.False(s.CanLeave(WizardStep.SignIn, None));
    }

    [Fact]
    public void CanLeave_SignIn_NeedsNameEndpointUserAndSecret()
    {
        Assert.False(SignedIn().CanLeave(WizardStep.SignIn, ["PORTAL3"]));
        var s = SignedIn(); s.Host = ""; Assert.False(s.CanLeave(WizardStep.SignIn, None));
        s = SignedIn(); s.PortText = "99999"; Assert.False(s.CanLeave(WizardStep.SignIn, None));
        s = SignedIn(); s.User = ""; Assert.False(s.CanLeave(WizardStep.SignIn, None));
        s = SignedIn(); s.Password = ""; Assert.False(s.CanLeave(WizardStep.SignIn, None));
    }

    [Fact]
    public void CanLeave_SignIn_KeyRules()
    {
        var pub = KeyFile("id.pub", "ssh-ed25519 AAAA bob@pc\n");
        Assert.False(SignedIn(pub).CanLeave(WizardStep.SignIn, None));

        var missing = Path.Combine(dir, "nope");
        Assert.False(SignedIn(missing).CanLeave(WizardStep.SignIn, None));

        var plain = KeyFile("plain", "-----BEGIN RSA PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----\n");
        var s = SignedIn(plain); s.Password = "";
        Assert.True(s.CanLeave(WizardStep.SignIn, None)); // key needs no password

        var enc = KeyFile("enc", "-----BEGIN ENCRYPTED PRIVATE KEY-----\nMIIE\n-----END ENCRYPTED PRIVATE KEY-----\n");
        s = SignedIn(enc); s.Passphrase = "";
        Assert.False(s.CanLeave(WizardStep.SignIn, None));
        s.Passphrase = "secret";
        Assert.True(s.CanLeave(WizardStep.SignIn, None));
    }

    [Fact]
    public void CanLeave_Folder_NeedsAFolderChoiceButEmptyMeansHome()
    {
        var s = new ConnectWizardState();
        Assert.False(s.CanLeave(WizardStep.Folder, None));
        s.ServerFolder = "";
        Assert.True(s.CanLeave(WizardStep.Folder, None));
    }

    [Fact]
    public void CanLeave_Goal_Rules()
    {
        var s = new ConnectWizardState();
        Assert.False(s.CanLeave(WizardStep.Goal, None));

        s.Goal = WizardGoal.Drive;
        Assert.False(s.CanLeave(WizardStep.Goal, None));
        s.DriveLetter = "X:";
        Assert.True(s.CanLeave(WizardStep.Goal, None));

        s.Goal = WizardGoal.CopyOnce; s.ServerFolder = "/up";
        s.LocalFolder = Path.Combine(dir, "missing");
        Assert.True(s.CanLeave(WizardStep.Goal, None)); // the path's shape only: this runs on each key
        Assert.Equal("This folder does not exist on this PC.", s.LocalFolderError); // asked when Next is pressed
        s.LocalFolder = dir;
        Assert.True(s.CanLeave(WizardStep.Goal, None));

        s.Goal = WizardGoal.KeepInSync; s.ServerFolder = "/";
        Assert.False(s.CanLeave(WizardStep.Goal, None));
        s.ServerFolder = "/site";
        Assert.True(s.CanLeave(WizardStep.Goal, None));
    }

    [Fact]
    public void CanLeave_KindAndReview_AlwaysTrue()
    {
        var s = new ConnectWizardState();
        Assert.True(s.CanLeave(WizardStep.Kind, None));
        Assert.True(s.CanLeave(WizardStep.Review, None));
        Assert.Equal("22", s.PortText);
        Assert.True(s.UseKey);
    }
}

using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// The Add drive side panel and its folder picker. No real rclone: lists are faked.
[Collection(nameof(SharedStatics))] // swaps the theme
public class AddMountFormTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly RcloneRemote[] Remotes =
    {
        new() { Name = "gd", Type = "drive" },
        new() { Name = "nas", Type = "sftp" },
    };

    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;

    private static Form Owner()
    {
        var owner = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 100),
            ClientSize = new Size(1288, 640), ShowInTaskbar = false,
        };
        owner.Show();
        return owner;
    }

    private static void Click(Form form, string field) => Field<Button>(form, field).PerformClick();

    private static string[] Segments(Form form) =>
        Descendants(form).OfType<RadioButton>().Where(r => r.Checked).Select(r => r.Text).ToArray();

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    [Fact]
    public void NewDrive_KeepsOpenedFiles_AndConnectsAtStart() => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        form.PresetRemoteName("nas");
        form.Show(owner);

        Assert.Equal(new[] { "Files you open" }, Segments(form));
        Assert.True(Field<ToggleButton>(form, "chkAutoMount") is { Switch: true, Checked: true });
        Assert.Equal("Add drive", Field<Button>(form, "btnOk").Text);
        Assert.Contains(Descendants(form).OfType<Label>(), l => l.Text == "Add a drive from nas");
        Click(form, "btnOk");

        var drive = form.Result!;
        Assert.Equal(("nas", "full", true), (drive.RemoteName, drive.VfsCacheMode, drive.AutoMount));
        Assert.Equal(("", "", "", "", ""), (drive.RemotePath, drive.ExtraFlags, drive.CacheDir, drive.VfsCacheMaxSize, drive.VfsCacheMinFreeSpace));
        Assert.Equal(DialogResult.OK, form.DialogResult);
    });

    // Saving without touching anything keeps a cache mode no segment stands for, and every advanced value.
    [Theory]
    [InlineData("minimal")]
    [InlineData("Writes")] // hand-edited settings: not one of the segment values
    public void Edit_KeepsWhatWasNotTouched(string mode) => Sta(() =>
    {
        var existing = new Mount
        {
            RemoteName = "nas", RemotePath = "/srv/photos", DriveLetter = "Q:", VfsCacheMode = mode,
            ExtraFlags = "--dir-cache-time 1h", CacheDir = Path.GetTempPath().TrimEnd('\\'),
            VfsCacheMaxSize = "10G", VfsCacheMinFreeSpace = "1G", AutoMount = false,
        };
        using var owner = Owner();
        using var form = new AddMountForm(Remotes, existing, new[] { existing });
        form.Show(owner);

        Assert.Empty(Segments(form));
        Assert.Equal("Save", Field<Button>(form, "btnOk").Text);
        Click(form, "btnOk");

        var saved = form.Result!;
        Assert.Equal(
            (existing.RemoteName, existing.RemotePath, existing.DriveLetter, mode, existing.ExtraFlags),
            (saved.RemoteName, saved.RemotePath, saved.DriveLetter, saved.VfsCacheMode, saved.ExtraFlags));
        Assert.Equal(
            (existing.CacheDir, "10G", "1G", false),
            (saved.CacheDir, saved.VfsCacheMaxSize, saved.VfsCacheMinFreeSpace, saved.AutoMount));
    });

    [Theory]
    [InlineData("No", "off")]
    [InlineData("Only changes", "writes")]
    [InlineData("Files you open", "full")]
    public void PickingASegment_SetsTheCacheMode(string segment, string mode) => Sta(() =>
    {
        var existing = new Mount { RemoteName = "gd", DriveLetter = "Q:", VfsCacheMode = "minimal" };
        using var owner = Owner();
        using var form = new AddMountForm(Remotes, existing, new[] { existing });
        form.Show(owner);

        Descendants(form).OfType<RadioButton>().Single(r => r.Text == segment).PerformClick();

        Assert.Equal(new[] { segment }, Segments(form));
        Click(form, "btnOk");
        Assert.Equal(mode, form.Result!.VfsCacheMode);
    });

    [Fact]
    public void ABadAdvancedValue_OpensAdvanced_AndSaysWhy() => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        form.Show(owner);
        var size = Field<TextBox>(form, "txtCacheMax");
        size.Text = "10GB";
        Assert.False(size.Visible); // Advanced starts closed

        Click(form, "btnOk");

        Assert.Null(form.Result);
        Assert.True(size.Visible);
        Assert.True(size.Focused);
        var error = Field<Label>(form, "lblError");
        Assert.True(error.Visible);
        Assert.Equal(VfsCacheLimits.ValidateSize("10GB"), error.Text);
        Assert.Equal(error.Text, size.AccessibleDescription);
    });

    [Fact]
    public void ALetterAnotherDriveHas_AndNoAccount_AreRefused() => Sta(() =>
    {
        using var owner = Owner();
        var other = new Mount { RemoteName = "gd", RemotePath = "Music", DriveLetter = "Q:" };
        var lost = new Mount { RemoteName = "gone", DriveLetter = "R:" };
        using var form = new AddMountForm(Remotes, lost, new[] { other, lost });
        form.Show(owner);
        var error = Field<Label>(form, "lblError");

        Click(form, "btnOk");
        Assert.Equal("Select an account.", error.Text);

        Field<ThemedDropDown>(form, "cbRemote").SelectedIndex = 0;
        var letter = Field<ThemedDropDown>(form, "cbDriveLetter");
        letter.AddItem("Q:");
        letter.SelectedItem = "Q:";
        Click(form, "btnOk");

        Assert.Contains("gd:Music", error.Text);
        Assert.Null(form.Result);
    });

    [Fact]
    public void ThePanel_SitsOnTheOwnersRightEdge_AsTallAsItsInside() => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        form.Show(owner);
        var inside = owner.RectangleToScreen(owner.ClientRectangle);

        Assert.Equal(FormBorderStyle.None, form.FormBorderStyle);
        Assert.Equal((inside.Right, inside.Top, inside.Height), (form.Bounds.Right, form.Bounds.Top, form.Height));
        Assert.Same(Field<TextBox>(form, "txtRemotePath"), Focused(form));
    });

    private static Control? Focused(Control root) =>
        Descendants(root).FirstOrDefault(c => c.Focused);

    // The way the app opens it: the owner is only known once ShowDialog has set it.
    [Fact]
    public void ShownAsADialog_ItStillDocksToTheOwner() => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        var placed = Rectangle.Empty;
        form.Shown += (_, _) => { placed = form.Bounds; form.DialogResult = DialogResult.Cancel; };

        form.ShowDialog(owner);

        var inside = owner.RectangleToScreen(owner.ClientRectangle);
        Assert.Equal((inside.Right, inside.Top, inside.Height), (placed.Right, placed.Top, placed.Height));
    });

    [Fact]
    public void ArrowKeys_MoveBetweenTheSegments_AndPick() => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        form.Show(owner);
        var full = Descendants(form).OfType<RadioButton>().Single(r => r.Checked);
        full.Focus();

        Key(full, Keys.Left);

        Assert.Equal(new[] { "Only changes" }, Segments(form));
    });

    // Esc cancels from every field, drop-downs included (they take Esc as their own input key).
    [Theory]
    [InlineData("txtRemotePath")]
    [InlineData("cbDriveLetter")]
    [InlineData("chkAutoMount")]
    public void Escape_Cancels(string field) => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        form.Show(owner);
        var control = Field<Control>(form, field);
        control.Focus();

        var msg = Message.Create(control.Handle, 0x100, (IntPtr)(int)Keys.Escape, IntPtr.Zero);
        Assert.True(control.PreProcessMessage(ref msg));

        Assert.Equal(DialogResult.Cancel, form.DialogResult);
        Assert.Null(form.Result);
    });

    [Fact]
    public void TheCloseButton_Cancels() => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        form.Show(owner);
        var close = Descendants(form).OfType<Button>().Single(b => b.AccessibleName == "Close");

        close.PerformClick();

        Assert.Equal(DialogResult.Cancel, form.DialogResult);
    });

    // Without rclone there is nothing to list folders with.
    [Fact]
    public void Browse_IsOffWithoutRclone() => Sta(() =>
    {
        using var owner = Owner();
        using var form = new AddMountForm(Remotes);
        form.Show(owner);

        Assert.False(Descendants(form).OfType<Button>().Single(b => b.AccessibleName == "Browse for a folder").Enabled);
    });

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void NothingClips_AtLargeText(ThemeMode mode) => Sta(() =>
    {
        var before = Theme.Mode;
        Theme.SetMode(mode);
        try
        {
            using var owner = Owner();
            using var form = new AddMountForm(Remotes);
            form.Show(owner);
            using var large = new Font(form.Font.FontFamily, form.Font.Size * 1.5f);
            form.Font = large;
            Descendants(form).OfType<Button>().Single(b => b.AccessibleName?.StartsWith("Advanced") == true).PerformClick();
            form.PerformLayout();

            foreach (var control in Descendants(form).Where(c => c.Visible && c is Label or ButtonBase or TextBox or ThemedDropDown))
            {
                Assert.True(control.Right <= control.Parent!.ClientSize.Width, $"{control.Text} is cut at the right");
                if (control is Label { AutoEllipsis: false } or ButtonBase)
                    Assert.True(control.Height >= control.GetPreferredSize(new Size(control.Width, 0)).Height, $"{control.Text} is cut");
                else
                    Assert.True(control.Height >= control.Font.Height, $"{control.Text} is cut");
            }
        }
        finally { Theme.SetMode(before); }
    });

    // A theme change reaches an open dialog, not only the main window.
    [Fact]
    public void ALiveThemeSwitch_RecoloursTheOpenPanel() => Sta(() =>
    {
        var before = Theme.Mode;
        Theme.SetMode(ThemeMode.Light);
        try
        {
            var main = Shell();
            using var form = new AddMountForm(Remotes);
            form.Show(main);

            Call(main, "LiveSwitchTheme", ThemeMode.Dark);

            Assert.Equal(Theme.SurfaceRaised, form.BackColor);
            Assert.All(Descendants(form).OfType<Label>(), l =>
                Assert.Contains(l.ForeColor, new[] { Theme.TextPrimary, Theme.TextSecondary, Theme.Critical }));
            Assert.Equal(Theme.TextPrimary, Field<ThemedDropDown>(form, "cbRemote").ForeColor);
        }
        finally { Theme.SetMode(before); }
    });

    // ---- folder listing ----

    private static string Calls(string exe) => File.ReadAllText(Path.Combine(Path.GetDirectoryName(exe)!, "calls.log"));

    private const string Listing =
        "[{\"Name\":\"zoo\",\"IsDir\":true},{\"Name\":\"Été & Co\",\"IsDir\":true},{\"Name\":\"a.txt\",\"IsDir\":false}]";

    [Fact]
    public async Task ListFolders_ReadsOneLevel_WithNonAsciiNames()
    {
        var exe = FakeRclone(Listing, "");

        var folders = await new RcloneConfigService(exe).ListFoldersAsync("gd", "My Photos", Array.Empty<string>(), default);

        Assert.Equal(new[] { "Été & Co", "zoo" }, folders);
        Assert.Contains("lsjson \"gd:My Photos\" --dirs-only --no-modtime --no-mimetype", Calls(exe));
        Assert.DoesNotContain("--config", Calls(exe));
    }

    [Fact]
    public async Task ListFolders_UsesTheDrivesOwnConfig_AndReportsRclonesLastLine()
    {
        var exe = FakeRclone("", "first line\r\n2026/12/11 10:00:00 NOTICE: Failed to lsjson: directory not found");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new RcloneConfigService(exe).ListFoldersAsync("gd", "", new[] { "--config", "other.conf" }, default));

        Assert.Contains("directory not found", failure.Message);
        Assert.Contains("--config other.conf", Calls(exe));
    }

    // An encrypted config opened by the drive's own password command: the list needs it too, and nothing else.
    [Fact]
    public async Task ListFolders_PassesTheDrivesPasswordCommand()
    {
        var exe = FakeRclone(Listing, "");
        var flags = RcloneMountService.SplitFlags("--password-command \"cmd /c echo x\" --vfs-cache-mode full");

        await new RcloneConfigService(exe).ListFoldersAsync("gd", "", flags, default);

        Assert.Contains("--password-command \"cmd /c echo x\"", Calls(exe));
        Assert.DoesNotContain("--vfs-cache-mode", Calls(exe));
    }

    // rclone reads "c:" as the local C: drive.
    [Fact]
    public async Task ListFolders_RefusesADriveLetterName() =>
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new RcloneConfigService("no-rclone.exe").ListFoldersAsync("c", "", Array.Empty<string>(), default));

    [Fact]
    public async Task ListFolders_GivesUpAfterTheTimeout()
    {
        var dir = Directory.CreateTempSubdirectory("rm-slow-rclone-").FullName;
        var exe = Path.Combine(dir, "rclone.cmd");
        File.WriteAllText(exe, "@echo off\r\nping -n 6 127.0.0.1 >nul\r\n");

        await Assert.ThrowsAsync<TimeoutException>(() => new RcloneConfigService(exe)
            { ListTimeout = TimeSpan.FromMilliseconds(300) }.ListFoldersAsync("gd", "", Array.Empty<string>(), default));
    }

    // A team drive or a root folder changes what "gd:" is: the list must open the same one the drive does.
    [Fact]
    public async Task ListFolders_PassesTheBackendsFlags_NotTheMountOnes()
    {
        var exe = FakeRclone(Listing, "");
        var flags = RcloneMountService.SplitFlags(
            "--drive-team-drive 0AB --vfs-cache-mode full --drive-shared-with-me --drive-root-folder-id=xyz " +
            "--dir-cache-time 1h --gcs-bucket-policy-only --sftp-user me");

        await new RcloneConfigService(exe).ListFoldersAsync("gd", "", flags, default,
            new[] { "drive", "google cloud storage", "" });

        Assert.Contains("--no-mimetype --drive-team-drive 0AB --drive-shared-with-me --drive-root-folder-id=xyz --gcs-bucket-policy-only\r\n",
            Calls(exe));
    }

    // rclone is gone, but something a password command started still holds its pipes.
    [Fact]
    public async Task ListFolders_GivesUp_WhenAChildKeepsThePipesOpen()
    {
        var dir = Directory.CreateTempSubdirectory("rm-held-pipes-").FullName;
        var exe = Path.Combine(dir, "rclone.cmd");
        File.WriteAllText(exe, "@echo off\r\necho []\r\nstart /b ping -n 12 127.0.0.1\r\n");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAsync<TimeoutException>(() => new RcloneConfigService(exe)
            { ListTimeout = TimeSpan.FromSeconds(1) }.ListFoldersAsync("gd", "", Array.Empty<string>(), default));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), clock.Elapsed.ToString());
    }

    // ---- where the panel opens ----

    [Theory]
    [InlineData(100, 100, 1000, 600, 660, 100, 440, 600)]  // inside the screen: the owner's right edge
    [InlineData(1500, 100, 1000, 600, 1480, 100, 440, 600)] // hangs off the right
    [InlineData(100, 700, 1000, 600, 660, 440, 440, 600)]   // under the taskbar
    [InlineData(-900, -50, 1000, 1200, 0, 0, 440, 1040)]    // off the left and the top, taller than the screen
    public void ThePanel_StaysInsideTheWorkingArea(int x, int y, int width, int height, int atX, int atY, int w, int h) =>
        Assert.Equal(new Rectangle(atX, atY, w, h),
            AddMountForm.DockBounds(new Rectangle(x, y, width, height), 440, new Rectangle(0, 0, 1920, 1040)));

    // A theme switch while the panel is open leaves the primary button's ring visible on its own fill.
    [Fact]
    public void ThePrimaryButtonsFocusRing_StandsOut_AfterALiveThemeSwitch() => Sta(() =>
    {
        var before = Theme.Mode;
        Theme.SetMode(ThemeMode.Light);
        try
        {
            var main = Shell();
            using var form = new AddMountForm(Remotes);
            form.Show(main);
            Call(main, "LiveSwitchTheme", ThemeMode.Dark);
            var ok = Field<Button>(form, "btnOk");
            ok.Focus();
            // The colour map can miss a fill: the ring must not be chosen by it.
            ok.BackColor = Color.Black;

            using var picture = new Bitmap(ok.Width, ok.Height);
            ok.DrawToBitmap(picture, new Rectangle(Point.Empty, ok.Size));

            Assert.Equal(Theme.TextOnAccent.ToArgb(), picture.GetPixel(ok.Width / 2, 2).ToArgb());
        }
        finally { Theme.SetMode(before); }
    });

    // ---- folder picker ----

    private static string Status(RemoteFolderDialog dialog) => Field<Label>(dialog, "lblStatus").Text;

    private static ListBox List(RemoteFolderDialog dialog) => Field<ListBox>(dialog, "lstFolders");

    private static void Key(Control control, Keys key)
    {
        var msg = Message.Create(control.Handle, 0x100, (IntPtr)(int)key, IntPtr.Zero);
        control.PreProcessMessage(ref msg);
    }

    [Fact]
    public void Picker_ListsOneLevel_GoesInAndUp_AndReturnsTheFolder() => Sta(() =>
    {
        var asked = new List<string>();
        var release = new TaskCompletionSource<IReadOnlyList<string>>();
        using var dialog = new RemoteFolderDialog("gd", "Photos", (path, _) =>
        {
            asked.Add(path);
            return path == "Photos" ? release.Task : Task.FromResult<IReadOnlyList<string>>(new[] { "2026" });
        });
        dialog.Show();
        var use = Field<Button>(dialog, "btnUse");

        Assert.Equal("Loading folders…", Status(dialog));
        Assert.False(use.Enabled);
        release.SetResult(new[] { "Trips" });
        PumpUntil(() => List(dialog).Items.Count == 1);
        Assert.True(use.Enabled);
        Assert.Equal("", Status(dialog));

        List(dialog).SelectedIndex = 0;
        List(dialog).Focus();
        Key(List(dialog), Keys.Enter); // opens, does not choose
        PumpUntil(() => asked.Count == 2 && List(dialog).Items.Count == 1);
        Assert.Equal("Photos/Trips", asked[1]);
        Assert.Equal(DialogResult.None, dialog.DialogResult);

        Click(dialog, "btnUp");
        PumpUntil(() => asked.Count == 3 && List(dialog).Items.Count == 1);
        Assert.Equal("Photos", asked[2]);

        use.PerformClick(); // nothing selected: the folder being shown
        Assert.Equal("Photos", dialog.SelectedPath);
        Assert.Equal(DialogResult.OK, dialog.DialogResult);
    });

    [Theory]
    [InlineData("", "docs", "docs")]
    [InlineData("/", "srv", "srv")] // the mount drops a leading "/", so the picker does too
    [InlineData("/home", "me", "home/me")]
    public void Picker_UseThisFolder_TakesTheSelectedOne(string start, string selected, string expected) => Sta(() =>
    {
        using var dialog = new RemoteFolderDialog("nas", start,
            (_, _) => Task.FromResult<IReadOnlyList<string>>(new[] { selected }));
        dialog.Show();
        PumpUntil(() => List(dialog).Items.Count == 1);
        List(dialog).SelectedIndex = 0;

        Click(dialog, "btnUse");

        Assert.Equal(expected, dialog.SelectedPath);
    });

    [Fact]
    public void Picker_Cancel_StopsTheListing() => Sta(() =>
    {
        var token = CancellationToken.None;
        using var dialog = new RemoteFolderDialog("gd", "", (_, ct) =>
        {
            token = ct;
            return new TaskCompletionSource<IReadOnlyList<string>>().Task;
        });
        dialog.Show();
        PumpUntil(() => token.CanBeCanceled);

        Descendants(dialog).OfType<Button>().Single(b => b.Text == "Cancel").PerformClick();

        Assert.True(token.IsCancellationRequested);
        Assert.Equal(DialogResult.Cancel, dialog.DialogResult);
    });

    [Fact]
    public void Picker_ErrorLine_IsRedacted_AndShort() => Sta(() =>
    {
        var failure = "couldn't fetch token={\"access_token\":\"SECRET1\"} pass=SECRET2 "
            + "{\"refresh_token\": \"SECRET3\"} https://bob:SECRET4@host/dav " + new string('x', 900);
        using var dialog = new RemoteFolderDialog("gd", "", (_, _) => throw new InvalidOperationException(failure));
        dialog.Show();
        PumpUntil(() => Status(dialog).StartsWith("Couldn't list"));

        Assert.DoesNotContain("SECRET", Status(dialog));
        Assert.True(Status(dialog).Length <= 240, Status(dialog).Length.ToString());
        Assert.False(Field<Button>(dialog, "btnUse").Enabled);
    });
}

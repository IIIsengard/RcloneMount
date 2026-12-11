using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// Redesign quick wins: switches, Choose service, Filters, the transfer default, dark logos, the Log page.
[Collection(nameof(SharedStatics))] // swaps the theme
public class QuickWinsTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    [Fact]
    public void SettingsToggles_AreSwitches_AndThemingKeepsTheirState() => Sta(() =>
    {
        var form = Shell();
        using var settings = new Panel();
        Call(form, "BuildSettingsTab", settings);
        Call(form, "ApplyThemeToSettingsTab", settings);

        var switches = Descendants(settings).OfType<ToggleButton>().Where(t => t.Switch).ToArray();

        Assert.Equal(new[] { "Start with Windows", "Check for updates at startup", "Auto-Install Updates", "Notifications" },
            switches.Select(t => t.Text));
        Assert.All(switches, t =>
        {
            Assert.Equal(AccessibleRole.CheckButton, t.AccessibilityObject.Role);
            Assert.Equal(t.Checked, t.AccessibilityObject.State.HasFlag(AccessibleStates.Checked));
        });
        // The theme picker is not a switch, and its picked choice still looks picked.
        Assert.Equal(Theme.AccentTint, ((ToggleButton)Get(form, "themeRadioAuto")!).BackColor);
        Assert.Equal(Theme.Accent, ((ToggleButton)Get(form, "themeRadioAuto")!).ForeColor);
    });

    // Display scaling grows the text, not the pixels the page is laid out in.
    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void SettingsPage_NothingClips_AtDisplayScaling(float scale) => Sta(() =>
    {
        var form = Shell();
        using var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false,
            ClientSize = new Size(LayoutMetrics.TabHostWidth, 578),
        };
        using var font = new Font(window.Font.FontFamily, window.Font.Size * scale);
        window.Font = form.Font = font;
        var page = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        window.Controls.Add(page);
        Call(form, "BuildSettingsTab", page);
        // At a real display scale the point-sized fonts grow too; the form's font does not reach them.
        foreach (var c in Descendants(page).Where(c => !c.Font.Equals(font)).ToList())
            c.Font = new Font(c.Font.FontFamily, c.Font.Size * scale, c.Font.Style);
        window.Show();
        page.PerformLayout();

        var shown = Descendants(page).Where(c => c.Visible && !(c is Label && c.Text.Length == 0)).ToArray();
        foreach (var c in shown)
        {
            var parent = c.Parent!;
            var what = $"{c.GetType().Name} '{c.Text}' {c.Bounds} in {parent.ClientSize}";
            Assert.True(c.Right <= parent.ClientSize.Width, "cut at the right: " + what);
            if (parent != page) Assert.True(c.Bottom <= parent.ClientSize.Height, "cut at the bottom: " + what);
            if (c is Button or Label { AutoEllipsis: false })
            {
                var needs = c.GetPreferredSize(Size.Empty);
                Assert.True(c.Width >= needs.Width && c.Height >= needs.Height, $"too small, needs {needs}: {what}");
            }
            else if (c is TextBox or ThemedDropDown)
                Assert.True(c.Height >= c.Font.Height, "too low: " + what);
            foreach (var other in shown.Where(o => o != c && o.Parent == parent))
                Assert.False(Rectangle.Inflate(c.Bounds, 0, -1).IntersectsWith(Rectangle.Inflate(other.Bounds, 0, -1)),
                    $"{what} covers '{other.Text}' {other.Bounds}");
        }

        if (scale != 1f) return;
        // The look at 100 %.
        Point At(string text) => shown.First(c => c.Text == text).Location;
        Assert.Equal(new Point(860, 30), At("Change..."));
        Assert.Equal(new Point(1005, 70), At("Open"));
        Assert.Equal(new Point(870, 24), At("Install Update"));
        Assert.Equal(new Point(965, 34), At("Reset"));
        Assert.Equal(new Point(275, 16), At("Dark"));
        Assert.Equal(new Point(165, 90), shown.Where(c => c.Text == "Download && Install").Last().Location);
        Assert.Equal(796, page.Controls.OfType<Panel>().Last().Top);
    });

    [Fact]
    public void ASwitch_FlipsOnClick_AndSaysSo() => Sta(() =>
    {
        using var host = new Form { ShowInTaskbar = false, Location = new Point(-3000, 0), StartPosition = FormStartPosition.Manual };
        var toggle = new ToggleButton { Switch = true, Text = "Notifications", AutoSize = true };
        host.Controls.Add(toggle);
        host.Show();

        Assert.False(toggle.AccessibilityObject.State.HasFlag(AccessibleStates.Checked));
        toggle.PerformClick();

        Assert.True(toggle.Checked);
        Assert.True(toggle.AccessibilityObject.State.HasFlag(AccessibleStates.Checked));
        // Wide enough for the switch, the whole label and "Off".
        Assert.True(toggle.Width > TextRenderer.MeasureText(toggle.Text + "Off", toggle.Font).Width + toggle.Font.Height * 2);
    });

    private static readonly RcloneProvider[] Providers =
    {
        new() { Name = "b2", Description = "Backblaze B2" },
        new() { Name = "dropbox", Description = "Dropbox" },
        new() { Name = "box", Description = "Box" },
        new() { Name = "onedrive", Description = "Microsoft OneDrive" },
        new() { Name = "drive", Description = "Google Drive" },
    };

    [Fact]
    public void ChooseService_ListsThePopularFirst_AndNothingIsPicked() => Sta(() =>
    {
        using var dialog = new ChooseProviderForm(Providers);
        var list = Field<ListBox>(dialog, "lstProviders");
        var next = Field<Button>(dialog, "btnOk");

        // Item 0 is the section heading.
        Assert.Equal(new[] { "Google Drive", "Microsoft OneDrive", "Dropbox", "Backblaze B2", "Box" },
            list.Items.Cast<object>().Skip(1).Select(i => i.ToString()));
        Assert.Equal(-1, list.SelectedIndex);
        Assert.False(next.Enabled);

        list.SelectedIndex = 1;
        Assert.True(next.Enabled);

        // A search rebuilds the list: nothing is picked again.
        Field<TextBox>(dialog, "txtSearch").Text = "box";
        Assert.Equal(-1, list.SelectedIndex);
        Assert.False(next.Enabled);
        Assert.Equal("", Field<Label>(dialog, "lblDescription").Text);

        list.SelectedIndex = 0; // the heading: moves on to the first service below it
        Assert.Equal(1, list.SelectedIndex);
        Assert.True(next.Enabled);
    });

    [Fact]
    public void Filters_HelpDoesNotCoverTheBox() => Sta(() =>
    {
        using var dialog = new FilterEditorDialog(new FilterRules());
        var box = Field<TextBox>(dialog, "txtPatterns");
        var help = dialog.Controls.OfType<Label>().Single(l => l.Text.StartsWith("Examples:"));

        Assert.True(help.Top + help.PreferredHeight <= box.Top, $"help ends at {help.Top + help.PreferredHeight}, box starts at {box.Top}");
        Assert.True(box.Bottom < dialog.Controls.OfType<Label>().Single(l => l.Text == "Size").Top);
    });

    [Theory]
    [InlineData("a", "b")]  // from the first account: the next one
    [InlineData("b", "a")]
    [InlineData("", "a")]   // from this PC: the first account
    public void Transfer_DestinationIsNotTheSourceAccount(string source, string expected) => Sta(() =>
    {
        var remotes = new[] { new RcloneRemote { Name = "a", Type = "mega" }, new RcloneRemote { Name = "b", Type = "mega" } };
        using var dialog = new TransferDialog(remotes, null, source, "");

        Assert.StartsWith(expected + " (", Field<ThemedDropDown>(dialog, "cbDestRemote").SelectedText);
    });

    [Fact]
    public void Transfer_WithOnlyTheSourceAccount_DestinationIsThisPc() => Sta(() =>
    {
        using var dialog = new TransferDialog(new[] { new RcloneRemote { Name = "a", Type = "mega" } }, null, "a", "");

        Assert.Equal("(Local disk)", Field<ThemedDropDown>(dialog, "cbDestRemote").SelectedText);
    });

    // The AWS logo is near-black: in dark mode it needs a light plate behind it.
    [Fact]
    public void ADarkLogo_GetsALightPlate_InDarkModeOnly() => Sta(() =>
    {
        using var empty = new Bitmap(8, 8);
        ProviderVisuals.RegisterIcon("aws", empty);
        var before = Theme.Mode;
        try
        {
            Color Middle(ThemeMode mode)
            {
                Theme.SetMode(mode);
                using var picture = new Bitmap(28, 28);
                using (var g = Graphics.FromImage(picture)) ProviderVisuals.DrawBadge(g, new Rectangle(0, 0, 28, 28), "AWS");
                return picture.GetPixel(14, 14);
            }

            Assert.Equal(0, Middle(ThemeMode.Light).A);
            var dark = Middle(ThemeMode.Dark);
            Assert.Equal(Theme.TextPrimary.ToArgb(), dark.ToArgb()); // TextPrimary of the mode now set: dark
        }
        finally { Theme.SetMode(before); }
    });

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);

    // Painting the placeholder wiped the box's border in dark mode, so an empty box looked disabled.
    [Fact]
    public void AnEmptyDarkBox_KeepsItsBorder_BehindThePlaceholder() => Sta(() =>
    {
        var before = Theme.Mode;
        Theme.SetMode(ThemeMode.Dark);
        try
        {
            using var host = new Form
            {
                FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                Location = new Point(-3000, 0), ShowInTaskbar = false, ClientSize = new Size(200, 60),
            };
            var box = new TextBox { Location = new Point(10, 10), Width = 150, PlaceholderText = "e.g. 10M" };
            host.Controls.Add(box);
            DialogTheme.Apply(host);
            host.ActiveControl = null;
            host.Show();
            for (var i = 0; i < 10; i++) { Application.DoEvents(); Thread.Sleep(10); }

            using var picture = new Bitmap(host.Width, host.Height);
            using (var g = Graphics.FromImage(picture))
            {
                var hdc = g.GetHdc();
                PrintWindow(host.Handle, hdc, 2); // PW_RENDERFULLCONTENT: DrawToBitmap leaves placeholders out
                g.ReleaseHdc(hdc);
            }

            var middle = box.Top + box.Height / 2;
            Assert.Equal(Theme.Idle.ToArgb(), picture.GetPixel(box.Left, middle).ToArgb());
            Assert.Equal(Theme.Idle.ToArgb(), picture.GetPixel(box.Right - 1, middle).ToArgb());
        }
        finally { Theme.SetMode(before); }
    });

    // A job's error text can quote a token or a password: neither the Log page nor activity.log keeps it.
    [Fact]
    public void TheActivityLog_HidesSecrets_AlsoThoseAlreadyInTheFile()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("rm-log-").FullName, "activity.log");
        File.WriteAllText(path, $"{DateTime.Now:o}\tError\told run: pass=hunter2\n");

        var log = new ActivityLog(persistPath: path);
        var shown = "";
        log.Appended += e => shown = e.Message;
        log.Error("Scheduled job 'x' failed: {\"access_token\":\"ya29.secret\"} https://me:pw123@host");

        var kept = string.Join("\n", log.Snapshot().Select(e => e.Message)) + shown + File.ReadAllText(path);
        Assert.DoesNotContain("hunter2", kept);
        Assert.DoesNotContain("ya29.secret", kept);
        Assert.DoesNotContain("pw123", kept);
        Assert.Contains("Scheduled job 'x' failed", shown);
    }
}

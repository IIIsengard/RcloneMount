using System.Drawing;
using System.Windows.Forms;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))] // switches the process-wide theme
public class LogPageTests
{
    [Fact]
    public void Log_HasATitle_LikeTheOtherPages() => Sta(() =>
    {
        var (_, page) = Page(new ActivityLog());
        page.PerformLayout();

        var header = page.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Top);
        var title = Assert.Single(header.Controls.OfType<Label>());
        Assert.Equal(("Log", 15f, true), (title.Text, title.Font.Size, title.Font.Bold));
        Assert.Equal(new Padding(12, 4, 0, 0), page.Padding);
        Assert.Equal(new Point(12, 4), header.Location);
        Assert.True(Text(page).Top >= header.Bottom, "the log runs under the title");
    });

    [Fact]
    public void ErrorsAndWarnings_AreColoured_InHistoryAndAsTheyArrive_AndAfterAThemeSwitch() => Sta(() =>
    {
        var before = Theme.Mode;
        Theme.SetMode(ThemeMode.Light);
        try
        {
            var log = new ActivityLog();
            log.Error("old failure\nsecond line of it");
            log.Info("old news");
            var (form, page) = Page(log);
            using var window = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ClientSize = new Size(900, 500) };
            form.Controls.Add(page); // the theme switch walks the form's controls
            var box = Text(page);
            log.Warn("new warning");
            log.Info("new news");

            void Check()
            {
                Assert.Equal(Theme.Critical.ToArgb(), Colour(box, "old failure"));
                Assert.Equal(Theme.Critical.ToArgb(), Colour(box, "second line of it"));
                Assert.Equal(Theme.TextPrimary.ToArgb(), Colour(box, "old news"));
                Assert.Equal(Theme.Warn.ToArgb(), Colour(box, "new warning"));
                Assert.Equal(Theme.TextPrimary.ToArgb(), Colour(box, "new news"));
                Assert.Contains("ERROR  old failure", box.Text); // the word stays: colour is not the only signal
                Assert.Contains("WARN   new warning", box.Text);
            }
            Check();

            var grouped = page.Controls.OfType<ListView>().Single();
            _ = grouped.Handle;
            var toggle = (ToggleButton)Get(form, "btnGroupErrors")!;
            toggle.Checked = true;
            toggle.Checked = false;
            Assert.Equal(new[] { Theme.Critical, Theme.Warn }.Select(c => c.ToArgb()).OrderBy(c => c),
                grouped.Items.Cast<ListViewItem>().Select(i => i.ForeColor.ToArgb()).OrderBy(c => c));

            box.Select(box.Text.IndexOf("old news", StringComparison.Ordinal), 8);
            Call(form, "LiveSwitchTheme", ThemeMode.Dark);

            Assert.Equal("old news", box.SelectedText); // recolouring leaves a selection to copy
            Check();
            Assert.Equal(new[] { Theme.Critical, Theme.Warn }.Select(c => c.ToArgb()).OrderBy(c => c),
                grouped.Items.Cast<ListViewItem>().Select(i => i.ForeColor.ToArgb()).OrderBy(c => c));

            log.Error("after the switch");
            Assert.Equal(Theme.Critical.ToArgb(), Colour(box, "after the switch"));
            Assert.Equal(box.TextLength, box.SelectionStart); // auto-scroll still follows the tail
        }
        finally { Theme.SetMode(before); }
    });

    private static (MainForm Form, Panel Page) Page(ActivityLog log)
    {
        var form = Shell();
        Set(form, "activityLog", log);
        var page = new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 578) };
        Call(form, "BuildLogTab", page);
        return (form, page);
    }

    private static RichTextBox Text(Panel page) => page.Controls.OfType<RichTextBox>().Single();

    private static int Colour(RichTextBox box, string find)
    {
        var (start, length) = (box.SelectionStart, box.SelectionLength);
        var at = box.Text.IndexOf(find, StringComparison.Ordinal);
        Assert.True(at >= 0, find);
        box.Select(at, find.Length);
        var colour = box.SelectionColor.ToArgb();
        box.Select(start, length);
        return colour;
    }
}

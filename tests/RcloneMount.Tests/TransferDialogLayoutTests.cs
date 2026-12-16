using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

internal static class DialogGeometry
{
    // A control's bounds in the dialog's client coordinates (the dialog is not scrolled in these tests).
    public static Rectangle Abs(Control c, Control root)
    {
        var r = c.Bounds;
        for (var p = c.Parent; p is not null && p != root; p = p.Parent) r.Offset(p.Location);
        return r;
    }
}

// The job dialog: one label column and one field column for every row, sized from the font, nothing clipped.
[Collection(nameof(SharedStatics))]
public class TransferDialogLayoutTests
{
    private static readonly RcloneRemote[] Remotes = { new() { Name = "r", Type = "mega" }, new() { Name = "s", Type = "drive" } };

    private static TransferDialog Open(bool saved, float scale)
    {
        var job = saved ? new TransferJob
        {
            Id = "a", Name = "nightly", Operation = "Copy", SourceRemote = "r", SourcePath = "s", DestRemote = "s", DestPath = "d",
            DryRun = true, Schedule = "every 6h", BwLimit = "10M",
        } : null;
        var d = new TransferDialog(Remotes, (_, _, _) => { }, "r", "", saveCallback: _ => { }, existingJob: job);
        if (scale != 1f) d.Font = new Font(d.Font.FontFamily, d.Font.Size * scale);
        d.StartPosition = FormStartPosition.Manual;
        d.Location = new Point(-4000, -4000);
        d.Show();
        Settle();
        return d;
    }

    // DoEvents leaves the base context behind: the next call must resume on this thread.
    private static void Settle()
    {
        var context = SynchronizationContext.Current;
        Application.DoEvents();
        SynchronizationContext.SetSynchronizationContext(context);
    }

    private static T Of<T>(TransferDialog d, string field) =>
        (T)typeof(TransferDialog).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(d)!;

    private static IEnumerable<Control> Leaves(Control root) =>
        root.Controls.Cast<Control>().Where(c => c.Visible).SelectMany(c => c.Controls.Cast<Control>().Any(k => k.Visible) ? Leaves(c) : new[] { c });

    private static void Snap(Form d, string name)
    {
        if (Environment.GetEnvironmentVariable("DIALOG_RENDER_OUT") is not { Length: > 0 } dir) return;
        using var bitmap = new Bitmap(d.Width, d.Height);
        d.DrawToBitmap(bitmap, new Rectangle(Point.Empty, d.Size));
        bitmap.Save(Path.Combine(dir, name));
    }

    [Theory]
    [InlineData(false, 1f)]
    [InlineData(true, 1f)]
    [InlineData(false, 1.5f)]
    [InlineData(true, 1.5f)]
    [InlineData(false, 2f)]
    [InlineData(true, 2f)]
    public void Fields_ShareOneColumn_InTheOrderTheyAreRead(bool saved, float scale) => Sta(() =>
    {
        using var d = Open(saved, scale);
        Rectangle R(string field) => DialogGeometry.Abs(Of<Control>(d, field), d);
        var fields = new[] { "txtName", "cbSourceRemote", "txtSourcePath", "cbOp", "cbDestRemote", "txtDestPath", "btnFilters", "chkDryRun", "txtBwLimit", "txtExtraFlags", "cbRuns" };

        // One left edge for every field, and one for every label.
        Assert.Single(fields.Select(f => R(f).Left).Distinct());
        var labels = Leaves(d).OfType<Label>().Where(l => l.Text is "Name:" or "Source account:" or "Source path:" or "Operation:" or "Destination account:"
            or "Destination path:" or "Files:" or "Bandwidth limit:" or "Extra rclone flags:" or "Runs:").ToArray();
        Assert.Equal(10, labels.Length);
        Assert.Single(labels.Select(l => DialogGeometry.Abs(l, d).Left).Distinct());
        Assert.True(R("txtName").Left > labels.Max(l => DialogGeometry.Abs(l, d).Right));

        // The wide fields end at one right edge; a local folder's "…" button takes room from the path box, not from the dialog.
        Assert.Single(new[] { "txtName", "cbSourceRemote", "txtSourcePath", "cbOp", "cbDestRemote", "txtDestPath", "txtExtraFlags" }.Select(f => R(f).Right).Distinct());
        var wide = R("txtName").Right;
        Of<ThemedDropDown>(d, "cbSourceRemote").SelectedIndex = 0;
        Settle();
        var browse = DialogGeometry.Abs(Of<Button>(d, "btnSourceBrowse"), d);
        Assert.True(browse.Right == wide && browse.Left >= R("txtSourcePath").Right && R("txtSourcePath").Left == R("txtName").Left);
        Assert.True(browse.Height <= R("txtSourcePath").Height + 2);

        // Top to bottom, as the tab key goes.
        var tops = fields.Select(f => R(f).Top).ToArray();
        Assert.Equal(tops.OrderBy(t => t), tops);
        Assert.Equal(fields.Length, tops.Distinct().Count());

        // Filters sit right under the paths they apply to, with their summary beside them.
        var summary = DialogGeometry.Abs(Of<Label>(d, "lblFiltersSummary"), d);
        Assert.True(R("btnFilters").Top >= R("txtDestPath").Bottom);
        Assert.True(R("btnFilters").Top - R("txtDestPath").Bottom <= R("txtDestPath").Height);
        Assert.True(summary.Left >= R("btnFilters").Right && summary.Top < R("btnFilters").Bottom && summary.Bottom > R("btnFilters").Top);
        Assert.Equal("No filters", Of<Label>(d, "lblFiltersSummary").Text);

        // The bandwidth box is about ten characters wide, with its hint to the right.
        var bw = R("txtBwLimit");
        var hint = DialogGeometry.Abs(Of<Label>(d, "lblBwHint"), d);
        Assert.InRange(bw.Width, TextRenderer.MeasureText("0000000000", d.Font).Width, TextRenderer.MeasureText("0000000000", d.Font).Width * 2);
        Assert.True(hint.Left >= bw.Right);
        Assert.Contains("10M", Of<Label>(d, "lblBwHint").Text);

        // The picker's choices start in the same column too.
        Assert.Equal(R("cbRuns").Left, DialogGeometry.Abs(Of<FlowLayoutPanel>(d, "flowDays"), d).Left);
    });

    [Theory]
    [InlineData(false, 1f)]
    [InlineData(true, 1f)]
    [InlineData(false, 1.5f)]
    [InlineData(true, 1.5f)]
    [InlineData(false, 2f)]
    [InlineData(true, 2f)]
    public void NothingClipsOrOverlaps_ForEveryOperation_AndTheWindowFitsTheScreen(bool saved, float scale) => Sta(() =>
    {
        using var d = Open(saved, scale);
        var op = Of<ThemedDropDown>(d, "cbOp");
        var workingArea = Screen.FromControl(d).WorkingArea;
        for (var i = 0; i < 6; i++) // copy .. bisync: each shows other options
        {
            op.SelectedIndex = i;
            if (i == 5) Of<ThemedDropDown>(d, "cbSourceRemote").SelectedIndex = 1; // an account side keeps Start usable
            Settle();
            Assert.True(d.Height <= workingArea.Height, $"op {i} at {scale}: {d.Height} > {workingArea.Height}");
            var scrolls = Of<Panel>(d, "body").VerticalScroll.Visible;
            var leaves = Leaves(d).ToArray();
            foreach (var c in leaves)
            {
                var r = DialogGeometry.Abs(c, d);
                var name = $"{c.GetType().Name} '{(c.Text.Length > 0 ? c.Text : c.AccessibleName)}' op {i} at {scale}";
                Assert.True(r.Right <= d.ClientSize.Width, name + $" right {r.Right} of {d.ClientSize.Width}");
                if (!scrolls) Assert.True(r.Bottom <= d.ClientSize.Height && r.Top >= 0 && r.Left >= 0, name + $" bottom {r.Bottom} of {d.ClientSize.Height}");
                if (c is CheckBox box) Assert.True(r.Width >= box.PreferredSize.Width, name + " is narrower than its text");
            }
            for (var a = 0; a < leaves.Length; a++)
                for (var b = a + 1; b < leaves.Length; b++)
                {
                    var (ra, rb) = (DialogGeometry.Abs(leaves[a], d), DialogGeometry.Abs(leaves[b], d));
                    Assert.False(ra.IntersectsWith(rb), $"{leaves[a].GetType().Name} '{leaves[a].Text}' overlaps {leaves[b].GetType().Name} '{leaves[b].Text}' op {i} at {scale}");
                }
            // The buttons are pinned under everything else.
            var bar = DialogGeometry.Abs(Of<Button>(d, "btnStart"), d).Top;
            if (!scrolls) Assert.All(leaves.Where(c => c is not Button { Text: "Update" or "Save" or "Start" or "Close" or "Initialise (resync)" }), c => Assert.True(DialogGeometry.Abs(c, d).Bottom <= bar, c.Text));
            if (i is 0 or 3 or 5) Snap(d, $"Dialog-{Theme.Mode}-{(saved ? "saved" : "new")}-{scale}-op{i}.png");
        }
    });

    // The permanent delete note can run to several lines: it wraps under its box, inside the window, and the
    // rows below move down for it.
    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void ALongPermanentDeleteNote_WrapsUnderItsBox(float scale) => Sta(() =>
    {
        var remotes = new[]
        {
            new RcloneRemote { Name = "un", Type = "union", Parameters = { ["upstreams"] = "mg: db: ut: sf:" } },
            new RcloneRemote { Name = "mg", Type = "mega" }, new RcloneRemote { Name = "db", Type = "dropbox" },
            new RcloneRemote { Name = "ut", Type = "" }, new RcloneRemote { Name = "sf", Type = "sftp" },
        };
        var job = new TransferJob { Id = "a", Name = "n", Operation = "Move", SourceRemote = "un", SourcePath = "s", DestRemote = "un", DestPath = "d", HardDelete = true };
        using var d = new TransferDialog(remotes, (_, _, _) => { }, "un", "", saveCallback: _ => { }, existingJob: job);
        if (scale != 1f) d.Font = new Font(d.Font.FontFamily, d.Font.Size * scale);
        d.StartPosition = FormStartPosition.Manual;
        d.Location = new Point(-4000, -4000);
        d.Show();
        Settle();
        Rectangle R(string field) => DialogGeometry.Abs(Of<Control>(d, field), d);
        var note = Of<Label>(d, "lblHardDelete");

        Assert.True(Of<CheckBox>(d, "chkHardDelete").Checked);
        Assert.True(note.Text.Length > 150, note.Text);
        Assert.True(R("lblHardDelete").Height >= 3 * d.Font.Height, $"{R("lblHardDelete").Height} at {scale}"); // wrapped
        Assert.True(R("lblHardDelete").Height >= note.PreferredSize.Height, "the note is cut off");
        Assert.True(R("lblHardDelete").Left > R("chkHardDelete").Left && R("lblHardDelete").Top >= R("chkHardDelete").Bottom);
        Assert.True(R("lblHardDelete").Right <= d.ClientSize.Width);
        Assert.True(R("lblHardDelete").Bottom <= R("txtBwLimit").Top);
        Snap(d, $"Dialog-{Theme.Mode}-long-note-{scale}.png");
    });

    // Pictures for a look by eye; only when DIALOG_RENDER_OUT names a folder.
    [Fact]
    public void Render() => Sta(() =>
    {
        if (Environment.GetEnvironmentVariable("DIALOG_RENDER_OUT") is not { Length: > 0 }) return;
        var before = Theme.Mode;
        try
        {
            foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
                foreach (var saved in new[] { false, true })
                    foreach (var scale in new[] { 1f, 1.5f, 2f })
                    {
                        Theme.SetMode(mode);
                        using var d = Open(saved, scale);
                        Snap(d, $"Dialog-{mode}-{(saved ? "saved" : "new")}-{scale}.png");
                    }
        }
        finally { Theme.SetMode(before); }
    });

    [Fact]
    public void TheWindowGrowsWithTheFont()
    {
        var heights = new List<int>();
        Sta(() =>
        {
            foreach (var scale in new[] { 1f, 1.5f, 2f })
            {
                using var d = Open(true, scale);
                heights.Add(d.ClientSize.Height);
            }
        });
        Assert.True(heights[0] < heights[1] && heights[1] <= heights[2], string.Join(",", heights));
    }
}

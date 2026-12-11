using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// The job dialog's schedule picker: choices only, so there is nothing to type wrong and nothing to warn about.
[Collection(nameof(SharedStatics))]
public class SchedulePickerTests
{
    private static TransferJob Saved(string schedule, bool paused = false) => new()
    {
        Id = "a", Name = "nightly", Operation = "Copy", SourceRemote = "r", SourcePath = "s", DestRemote = "r", DestPath = "d",
        DryRun = true, Schedule = schedule, SchedulePaused = paused,
    };

    private static TransferDialog Open(TransferJob? job, List<TransferJob>? saved = null) =>
        new(new[] { new RcloneRemote { Name = "r", Type = "mega" } }, (_, _, _) => { }, "r", "s",
            saveCallback: j => saved?.Add(j), existingJob: job);

    private static T Of<T>(TransferDialog d, string field) =>
        (T)typeof(TransferDialog).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(d)!;

    private static string Summary(TransferDialog d) => Of<Label>(d, "lblScheduleSummary").Text;
    private static ThemedDropDown Runs(TransferDialog d) => Of<ThemedDropDown>(d, "cbRuns");
    private static CheckBox[] Days(TransferDialog d) => Of<CheckBox[]>(d, "chkDays");
    private static Button Save(TransferDialog d) => Of<Button>(d, "btnSave");

    private static string SavedText(TransferDialog d, List<TransferJob> saved)
    {
        saved.Clear();
        typeof(TransferDialog).GetMethod("SaveJob", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(d, null);
        return Assert.Single(saved).Schedule;
    }

    [Fact]
    public void ThereIsNoTextBoxOrRedLineForTheSchedule() => Sta(() =>
    {
        using var d = Open(null);

        Assert.Null(typeof(TransferDialog).GetField("txtSchedule", BindingFlags.Instance | BindingFlags.NonPublic));
        Assert.Null(typeof(TransferDialog).GetField("lblScheduleError", BindingFlags.Instance | BindingFlags.NonPublic));
        Assert.Equal(new[] { "Manual only", "Every N hours", "Every day", "Weekdays", "Chosen days" }, Runs(d).Items.Select(i => i.ToString()));
        Assert.Equal("Manual only: runs when you press Run.", Summary(d));
        Assert.False(Of<Label>(d, "lblScheduleNote").Visible);
    });

    [Theory]
    [InlineData("daily 02:00", 2, true, false, false, "Runs every day at 02:00. Next run: ")]
    [InlineData("weekdays 21:30", 3, true, false, false, "Runs weekdays at 21:30. Next run: ")]
    [InlineData("every 6h", 1, false, true, false, "Runs every 6 hours. Next run: ")]
    [InlineData("sat,sun 09:00", 4, true, false, true, "Runs on Sat, Sun at 09:00. Next run: ")]
    public void ASavedSchedule_OpensWithTheRightControls(string text, int runs, bool time, bool hours, bool days, string sentence) => Sta(() =>
    {
        using var d = Open(Saved(text));
        d.StartPosition = FormStartPosition.Manual; // Visible is only true on a shown window
        d.Location = new Point(-4000, -4000);
        d.Show();

        Assert.Equal(runs, Runs(d).SelectedIndex);
        Assert.Equal((time, hours, days), (Of<ThemedDropDown>(d, "cbHour").Visible, Of<NumericUpDown>(d, "nudHours").Visible, Of<FlowLayoutPanel>(d, "flowDays").Visible));
        Assert.StartsWith(sentence, Summary(d));
        Assert.True(Of<Label>(d, "lblScheduleNote").Visible);
        Assert.Contains("open", Of<Label>(d, "lblScheduleNote").Text);
    });

    [Fact]
    public void AnyMinuteOfASavedJob_IsOfferedAndKept() => Sta(() =>
    {
        var saved = new List<TransferJob>();
        using var d = Open(Saved("daily 03:07"), saved);

        Assert.Equal("07", Of<ThemedDropDown>(d, "cbMinute").SelectedText);
        Assert.Equal(new[] { "00", "05", "07", "10" }, Of<ThemedDropDown>(d, "cbMinute").Items.Take(4).Select(i => i.ToString()));
        Assert.Equal("daily 03:07", SavedText(d, saved)); // not touched
        Of<ThemedDropDown>(d, "cbHour").SelectedIndex = 4;
        Assert.Equal("daily 04:07", SavedText(d, saved));
    });

    // Text written by hand or by an older version is not rewritten by an unrelated edit.
    [Theory]
    [InlineData("Daily 3:5")]
    [InlineData("mon,tue,wed,thu,fri 03:00")]
    [InlineData("EVERY 6H")]
    public void ASavedText_IsKeptExactly_UntilThePickerIsUsed(string text) => Sta(() =>
    {
        var saved = new List<TransferJob>();
        using var d = Open(Saved(text), saved);
        Of<TextBox>(d, "txtName").Text = "renamed";

        Assert.Equal(text, SavedText(d, saved));
    });

    [Fact]
    public void TheChoices_WriteTheExistingSyntax_WithSensibleDefaults() => Sta(() =>
    {
        var saved = new List<TransferJob>();
        using var d = Open(Saved(""), saved);
        var results = new List<string>();
        foreach (var index in new[] { 1, 2, 3, 4, 0 })
        {
            Runs(d).SelectedIndex = index;
            results.Add(SavedText(d, saved));
        }

        Assert.Equal(new[] { "every 6h", "daily 02:00", "weekdays 02:00", "mon,tue,wed,thu,fri 02:00", "" }, results);
        var hours = Of<NumericUpDown>(d, "nudHours");
        Assert.Equal((1m, 168m), (hours.Minimum, hours.Maximum));
        hours.Value = 168;
        Runs(d).SelectedIndex = 1;
        Assert.Equal("every 168h", SavedText(d, saved));
    });

    [Fact]
    public void ChosenDays_WithNoneTicked_ShowAGreyHint_AndSaveIsOff_NeverAWarning() => Sta(() =>
    {
        var saved = new List<TransferJob>();
        using var d = Open(Saved("mon,wed 21:30"), saved);
        var summary = Of<Label>(d, "lblScheduleSummary");
        Assert.True(Save(d).Enabled);

        foreach (var box in Days(d)) box.Checked = false;

        Assert.Equal("Pick at least one day.", summary.Text);
        Assert.Equal(Theme.TextSecondary, summary.ForeColor);
        Assert.False(Save(d).Enabled);
        typeof(TransferDialog).GetMethod("SaveJob", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(d, null);
        Assert.Empty(saved); // nothing is saved, and no message box was needed to say so

        Days(d)[5].Checked = true; // Saturday
        Assert.True(Save(d).Enabled);
        Assert.Equal("sat 21:30", SavedText(d, saved));
        Assert.Equal(Theme.TextPrimary, summary.ForeColor);
    });

    [Fact]
    public void ASavedTextThePickerCannotShow_IsKeptUntilTheUserChoosesAnother() => Sta(() =>
    {
        var saved = new List<TransferJob>();
        using var d = Open(Saved("whenever"), saved);

        Assert.StartsWith("The saved schedule \"whenever\" is not one this window knows", Summary(d));
        Assert.Equal("whenever", SavedText(d, saved));
        Runs(d).SelectedIndex = 2;
        Assert.Equal("daily 02:00", SavedText(d, saved));
    });

    [Fact]
    public void APausedJob_SaysSoInTheSentence() => Sta(() =>
    {
        using var d = Open(Saved("daily 02:00", paused: true));

        Assert.Contains("The schedule is paused", Summary(d));
    });

    // For looking at: set SCHED_RENDER_OUT to a folder.
    private static void Snap(Form d, string file)
    {
        if (Environment.GetEnvironmentVariable("SCHED_RENDER_OUT") is not { Length: > 0 } dir) return;
        using var bitmap = new Bitmap(d.Width, d.Height);
        d.DrawToBitmap(bitmap, new Rectangle(Point.Empty, d.Size));
        bitmap.Save(Path.Combine(dir, file));
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1f)]
    [InlineData(ThemeMode.Dark, 1f)]
    [InlineData(ThemeMode.Light, 1.5f)]
    public void ThePicker_FitsInsideTheWindow_InEveryChoice_AndNothingOverlaps(ThemeMode mode, float scale) => Sta(() =>
    {
        var before = Theme.Mode;
        try
        {
            Theme.SetMode(mode);
            using var d = Open(Saved(""));
            if (scale != 1f) d.Font = new Font(d.Font.FontFamily, d.Font.Size * scale);
            d.StartPosition = FormStartPosition.Manual;
            d.Location = new Point(-4000, -4000);
            d.Show();
            var box = Of<FlowLayoutPanel>(d, "scheduleBox");
            foreach (var index in new[] { 0, 1, 2, 3, 4 })
            {
                Runs(d).SelectedIndex = index;
                Application.DoEvents();
                var kids = new Control[] { Runs(d), Of<NumericUpDown>(d, "nudHours"), Of<ThemedDropDown>(d, "cbHour"), Of<ThemedDropDown>(d, "cbMinute") }
                    .Where(c => c.Visible).ToList();
                var buttons = DialogGeometry.Abs(Save(d), d).Top;
                Assert.All(kids, c => Assert.True(DialogGeometry.Abs(c, d) is var r && r.Right <= d.ClientSize.Width && r.Bottom <= buttons, c.AccessibleName));
                Assert.True(DialogGeometry.Abs(box, d) is var b && b.Right <= d.ClientSize.Width && b.Bottom <= buttons, $"{index} at {scale}");
                var note = Of<Label>(d, "lblScheduleNote");
                var summary = Of<Label>(d, "lblScheduleSummary");
                Assert.True(summary.Bottom <= (note.Visible ? note.Top : box.Height) + 1 && summary.Right <= box.Width);
                Assert.True(DialogGeometry.Abs(Save(d), d).Bottom <= d.ClientSize.Height && DialogGeometry.Abs(Of<Button>(d, "btnCancel"), d).Right <= d.ClientSize.Width);
                if (index == 4)
                    Assert.True(DialogGeometry.Abs(Of<FlowLayoutPanel>(d, "flowDays"), d).Bottom <= DialogGeometry.Abs(summary, d).Top);
                if (index == 4 && scale == 1f) // the state with no day ticked: a grey hint, Save off
                {
                    foreach (var day in Days(d)) day.Checked = false;
                    Application.DoEvents();
                    Snap(d, $"Sched-dialog-{mode}-nodays.png");
                    foreach (var day in Days(d).Take(5)) day.Checked = true;
                }
                if (index is 2 or 3)
                {   // left to right: at, hour, ":", minute
                    var xs = new Control[] { Of<Label>(d, "lblAt"), Of<ThemedDropDown>(d, "cbHour"), Of<Label>(d, "lblColon"), Of<ThemedDropDown>(d, "cbMinute") }
                        .Select(c => c.PointToScreen(Point.Empty).X).ToArray();
                    Assert.Equal(xs.OrderBy(x => x), xs);
                }
                if (index is 0 or 1 or 4) Snap(d, $"Sched-dialog-{mode}-{(scale == 1f ? "" : "150-")}{index}.png");
            }
        }
        finally { Theme.SetMode(before); }
    });
}

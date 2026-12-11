using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.UI;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))] // swaps the process-wide theme
public class ThemeContrastTests
{
    // Every text colour with every background the app draws it on. All of it is small text: AA needs 4.5:1.
    private static readonly (string Text, string[] Backgrounds)[] Pairs =
    {
        ("TextPrimary",   new[] { "SurfaceBase", "SurfaceRaised", "SurfaceSunken", "RailActiveBg", "RailHoverBg", "WarnTint", "AccentTint" }),
        ("TextSecondary", new[] { "SurfaceBase", "SurfaceRaised", "SurfaceSunken", "RailActiveBg", "RailHoverBg", "BorderEmphasis", "AccentTint" }),
        ("TextTertiary",  new[] { "SurfaceBase", "SurfaceRaised", "SurfaceSunken", "RailActiveBg", "RailHoverBg", "AccentTint" }),
        ("Accent",        new[] { "SurfaceBase", "SurfaceRaised", "SurfaceSunken", "AccentTint" }),
        ("AccentHover",   new[] { "SurfaceBase", "SurfaceRaised", "WarnTint" }),
        ("Good",          new[] { "SurfaceBase", "SurfaceRaised", "SurfaceSunken", "GoodTint", "AccentTint" }),
        ("Warn",          new[] { "SurfaceBase", "SurfaceRaised", "SurfaceSunken", "WarnTint", "AccentTint" }),
        ("Critical",      new[] { "SurfaceBase", "SurfaceRaised", "SurfaceSunken", "CriticalTint", "AccentTint" }),
        ("Idle",          new[] { "SurfaceRaised", "IdleTint" }),
        ("TextOnAccent",  new[] { "AccentFill", "AccentFillHover" }),
        ("TextOnWarn",    new[] { "Warn" }),
    };

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void TextColours_OnTheirBackgrounds_MeetAA(ThemeMode mode) => In(mode, () =>
    {
        static Color Token(string name) => (Color)typeof(Theme).GetProperty(name)!.GetValue(null)!;
        var low = from pair in Pairs
                  from background in pair.Backgrounds
                  let ratio = Contrast(Token(pair.Text), Token(background))
                  where ratio < 4.5
                  select $"{pair.Text} on {background} {ratio:F2}";
        Assert.Empty(low.ToArray());
    });

    // The real buttons, in each state: "Disconnect anyway" and Remove (warn), OK and Resume (accent).
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void FilledDialogButtons_MeetAA_InEveryState(ThemeMode mode) => In(mode, () => RunSta(() =>
    {
        using var remove = Confirm(destructive: true);
        using var resume = Confirm(destructive: false);
        using var password = new ConfigPasswordDialog();
        using var uploads = new PendingUploadsDialog("Disconnect", 2, true, () => Task.FromResult<int?>(2));
        var buttons = new[]
        {
            Button(remove, "Go"), Button(resume, "Go"),
            password.Controls.OfType<Button>().Single(b => b.DialogResult != DialogResult.Cancel),
            Button(uploads, "Disconnect anyway"),
        };

        Assert.All(buttons, b => Assert.All(
            new[] { b.BackColor, b.FlatAppearance.MouseOverBackColor, b.FlatAppearance.MouseDownBackColor },
            back => Assert.True(Contrast(b.ForeColor, back) >= 4.5, $"{b.Text} {mode} {back} {Contrast(b.ForeColor, back):F2}")));
    }));

    // A live theme switch swaps colours by value: two tokens that look alike in one theme must in the other.
    [Theory]
    [InlineData(ThemeMode.Light, ThemeMode.Dark)]
    [InlineData(ThemeMode.Dark, ThemeMode.Light)]
    public void LiveSwitch_NoTwoTokensCollide(ThemeMode from, ThemeMode to)
    {
        Color[] old = null!, now = null!;
        In(from, () => old = Theme.SnapshotAll());
        In(to, () => now = Theme.SnapshotAll());

        for (var i = 0; i < old.Length; i++)
            for (var j = i + 1; j < old.Length; j++)
                if (old[i] == old[j])
                    Assert.True(now[i] == now[j], $"tokens {i} and {j} share {old[i]} in {from}");
    }

    private static Form Confirm(bool destructive) => (Form)Activator.CreateInstance(typeof(ConfirmDialog),
        BindingFlags.Instance | BindingFlags.NonPublic, null,
        new object[] { "Title", "Message", "Go", "Cancel", destructive }, null)!;

    private static Button Button(Control root, string text) =>
        Descendants(root).OfType<Button>().Single(b => b.Text == text);

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static void In(ThemeMode mode, Action body)
    {
        var before = Theme.Mode;
        try
        {
            Theme.SetMode(mode);
            body();
        }
        finally { Theme.SetMode(before); }
    }

    // The client_id banner's 8.75 pt link sits on WarnTint: WCAG AA needs 4.5:1 for normal-size text.
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void BannerLink_OnWarnTint_MeetsAA(ThemeMode mode)
    {
        var before = Theme.Mode;
        try
        {
            Theme.SetMode(mode);
            Assert.True(Contrast(Theme.AccentHover, Theme.WarnTint) >= 4.5, $"link {mode}");
            Assert.True(Contrast(Theme.TextPrimary, Theme.WarnTint) >= 4.5, $"pressed link {mode}");
        }
        finally { Theme.SetMode(before); }
    }

    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Lin(int v) { var s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }
}

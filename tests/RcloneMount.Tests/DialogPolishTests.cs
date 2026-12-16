using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// Page titles and section headers, the dialogs' buttons, and the short form for a new sign-in account.
[Collection(nameof(SharedStatics))] // builds the main window
public class DialogPolishTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, Private)!.GetValue(owner)!;

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    [Theory]
    [InlineData("BuildSettingsTab", "Settings", "Prerequisites|RcloneMount|Startup & updates|Appearance|Backup & data")]
    [InlineData("BuildAboutTab", "About", "License|Third-party components|Privacy|Support & diagnostics|Warranty")]
    public void ScrollingPages_HaveATitle_AndSentenceCaseHeaders(string build, string name, string sections) => Sta(() =>
    {
        var form = Shell();
        using var page = new Panel { AutoScroll = true };
        Call(form, build, page);

        var title = Assert.Single(page.Controls.OfType<Label>(), l => l.Font.Size == 15f);
        Assert.Equal(name, title.Text);
        Assert.Equal(new Point(12, 4), title.Location); // where Drives, Transfers and Jobs have theirs
        var rest = page.Controls.Cast<Control>().Where(c => c != title).ToArray();
        Assert.All(rest, c => Assert.True(c.Top >= title.Top + title.PreferredHeight, $"{c.Text} {c.Bounds}"));
        Assert.Equal(sections.Split('|'), rest.OfType<Label>().Select(l => l.Text));
    });

    // ---- dialog buttons ----

    private static readonly RcloneProvider Drive = new()
    {
        Name = "drive", Description = "Google Drive",
        Options =
        {
            Option("client_id"),
            Option("client_secret"),
            Option("scope", examples: new[] { "drive", "drive.readonly" }),
            Option("service_account_file"),
            new() { Name = "token", Hide = 3 },
            new() { Name = "chunk_size", Advanced = true, DefaultStr = "8Mi" },
        },
    };

    private static RcloneProviderOption Option(string name, bool required = false, string fallback = "",
        string[]? examples = null, bool exclusive = false) => new()
    {
        Name = name, Required = required, DefaultStr = fallback, Exclusive = exclusive,
        Examples = (examples ?? Array.Empty<string>()).Select(v => new RcloneProviderExample { Value = v }).ToList(),
    };

    [Theory]
    [InlineData("choose")]
    [InlineData("account")]
    [InlineData("filters")]
    [InlineData("job")]
    public void DialogButtons_AreRounded_AndOnlyTheDefaultOneIsFilled(string which) => Sta(() =>
    {
        using Form dialog = which switch
        {
            "choose" => new ChooseProviderForm(new[] { Drive }),
            "account" => Account(Drive),
            "filters" => new FilterEditorDialog(new FilterRules()),
            _ => new TransferDialog(Array.Empty<RcloneRemote>(), (_, _, _) => { }, "", "", saveCallback: _ => { }),
        };

        var buttons = Descendants(dialog).OfType<Button>().ToArray();

        Assert.All(buttons, b => Assert.IsType<GlyphButton>(b));
        Assert.Same(dialog.AcceptButton, Assert.Single(buttons.OfType<GlyphButton>(), b => b.Primary));
        Assert.Equal(Theme.SurfaceRaised, dialog.BackColor); // the Add drive panel's surface
    });

    // ---- new account with browser sign-in ----

    private static EditRemoteForm Account(RcloneProvider provider, Dictionary<string, string>? seed = null, string? editing = null) =>
        new(provider, seed, editing, Array.Empty<string>());

    private static string[] Shown(EditRemoteForm form) => Field<Panel>(form, "panelFields").Controls.OfType<Label>()
        .Where(l => l.Left < 100).Select(l => l.Text).ToArray(); // the label column

    private static Dictionary<string, string> Save(EditRemoteForm form)
    {
        Field<TextBox>(form, "txtName").Text = "gd";
        typeof(EditRemoteForm).GetMethod("BtnOk_Click", Private)!.Invoke(form, new object?[] { null, EventArgs.Empty });
        return form.ResultValues;
    }

    private static readonly string[] All = { "Name *", "client_id", "client_secret", "scope", "service_account_file" };

    [Fact]
    public void ANewSignInAccount_AsksOnlyForAName_UntilAdvancedIsShown() => Sta(() =>
    {
        using var form = Account(Drive);
        var advanced = Field<CheckBox>(form, "chkShowAdvanced");

        Assert.Equal(new[] { "Name *" }, Shown(form));
        advanced.Checked = true;
        Assert.Equal(All.Append("chunk_size"), Shown(form));
        advanced.Checked = false;
        Assert.Equal(new[] { "Name *" }, Shown(form));
        Assert.Empty(Save(form));
    });

    [Fact]
    public void WhatIsTyped_OrSeeded_StaysVisible() => Sta(() =>
    {
        using var typed = Account(Drive);
        var advanced = Field<CheckBox>(typed, "chkShowAdvanced");
        advanced.Checked = true;
        Field<Panel>(typed, "panelFields").Controls.OfType<TextBox>().First(t => t.Text == "" && t.Top > 40).Text = "mine";
        advanced.Checked = false;
        Assert.Equal(new[] { "Name *", "client_id" }, Shown(typed));
        Assert.Equal("mine", Save(typed)["client_id"]);

        // Duplicate seeds the source account's values.
        using var copy = Account(Drive, new() { ["scope"] = "drive.readonly" });
        Assert.Equal(new[] { "Name *", "scope" }, Shown(copy));
        Assert.Equal("drive.readonly", Save(copy)["scope"]);
    });

    // Enterprise File Fabric has a token option, yet needs its permanent_token typed in.
    [Fact]
    public void ASignInBackendsOwnFields_AreNotHidden() => Sta(() =>
    {
        var provider = new RcloneProvider
        {
            Name = "filefabric",
            Options = { Option("url", required: true), Option("permanent_token"), new() { Name = "token", Advanced = true } },
        };
        using var form = Account(provider);

        Assert.Equal(new[] { "Name *", "url *", "permanent_token" }, Shown(form));
    });

    // A hidden field is saved as a shown one was: a required default is still written.
    [Fact]
    public void HidingAField_DoesNotChangeWhatIsSaved_AndAMissingRequiredOneStaysAsked() => Sta(() =>
    {
        var provider = new RcloneProvider
        {
            Name = "onedrive",
            Options =
            {
                Option("region", required: true, fallback: "global", examples: new[] { "global", "us" }, exclusive: true),
                Option("type", examples: new[] { "personal", "business" }, exclusive: true),
                Option("user", required: true),
                new() { Name = "token", Hide = 3 },
            },
        };
        using var form = Account(provider);

        // An empty field that sign-in does not fill in itself stays in sight.
        Assert.Equal(new[] { "Name *", "type", "user *" }, Shown(form));
        Field<Panel>(form, "panelFields").Controls.OfType<TextBox>().Last().Text = "me";
        var saved = Save(form);
        Assert.Equal("global", saved["region"]);
        Assert.Equal("personal", saved["type"]); // an exclusive list picks its first entry, shown or not
        Assert.Equal("me", saved["user"]);
    });

    [Fact]
    public void EditingAnAccount_OrOneWithoutSignIn_ShowsTheFieldsAsBefore() => Sta(() =>
    {
        // The shared-key notice sends the user to Edit to paste client_id.
        using var edit = Account(Drive, new(), editing: "gd");
        Assert.Equal(All, Shown(edit));
        // Each field still follows its label, which is where a screen reader takes the name from.
        var fields = Field<Panel>(edit, "panelFields").Controls.Cast<Control>().ToList();
        Assert.IsType<TextBox>(fields[fields.FindIndex(c => c.Text == "client_id") + 1]);

        using var keys = Account(new RcloneProvider { Name = "b2", Options = { Option("account", required: true), Option("endpoint") } });
        Assert.Equal(new[] { "Name *", "account *", "endpoint" }, Shown(keys));
    });
}

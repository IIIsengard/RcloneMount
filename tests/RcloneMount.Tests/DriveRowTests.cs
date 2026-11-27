using System.Drawing;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.UI;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))] // paints with the process-wide theme
public class DriveRowTests
{
    [Fact]
    public void Bind_ShowsThePrimaryAction() => Sta(() =>
    {
        using var row = Row(new Mount { RemoteName = "r", DriveLetter = "G:", MountFailed = true }, MountRowStatus.Stopped);

        Assert.Equal("Try again", row.PrimaryButton.Text);
        Assert.Equal("Try again G:", row.PrimaryButton.AccessibleName);
        Assert.Equal("More G:", row.MoreButton.AccessibleName);
        Assert.False(row.PrimaryButton.TabStop);
        Assert.False(row.MoreButton.TabStop);
    });

    [Fact]
    public void Keys_RaiseActions() => Sta(() =>
    {
        using var row = Row(Drive(), MountRowStatus.Mounted);
        var (actions, menus) = Listen(row);

        foreach (var key in new[] { Keys.Enter, Keys.Space, Keys.Delete })
            Press(row, key);

        Assert.Equal(new[] { DriveAction.Open, DriveAction.Disconnect, DriveAction.Remove }, actions);
        Assert.Empty(menus);

        actions.Clear();
        Press(row, Keys.Apps);
        Assert.Single(menus);
        Press(row, Keys.Shift | Keys.F10);
        Assert.Equal(2, menus.Count);
        Assert.Empty(actions);

        foreach (var key in new[] { Keys.Up, Keys.Down, Keys.Home, Keys.End }) // the page's, to move between rows
            Assert.True(IsInputKey(row, key), $"{key} would move focus out of the row");
    });

    [Fact]
    public void Space_OnALostRemote_DoesNothing() => Sta(() =>
    {
        using var row = new DriveRow();
        row.Bind(Drive(), MountRowStatus.Stopped, remoteLost: true, remote: null);
        var (actions, menus) = Listen(row);

        Press(row, Keys.Space);

        Assert.Empty(actions);
        Assert.Empty(menus);
    });

    [Fact]
    public void ButtonsAndMouse_RaiseTheSameEvents() => Sta(() =>
    {
        using var row = Row(Drive(), MountRowStatus.Stopped);
        var (actions, menus) = Listen(row);

        row.PrimaryButton.PerformClick();
        Mouse(row, "OnMouseDoubleClick", MouseButtons.Left);
        Mouse(row, "OnMouseDoubleClick", MouseButtons.Right);
        Assert.Equal(new[] { DriveAction.Connect, DriveAction.Connect }, actions);
        Assert.Empty(menus);

        row.MoreButton.PerformClick();
        Mouse(row, "OnMouseUp", MouseButtons.Right);
        Mouse(row, "OnMouseUp", MouseButtons.Left);
        Assert.Equal(2, menus.Count);
        Assert.Equal(2, actions.Count);
    });

    // Left on a button, the focus would take Enter, Space and the arrows away from the row.
    [Fact]
    public void ClickingAButton_LeavesTheFocusOnTheRow() => Sta(() =>
    {
        using var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false,
        };
        var row = Row(Drive(), MountRowStatus.Mounted);
        window.Controls.Add(row);
        window.Show();
        foreach (var button in new[] { row.PrimaryButton, row.MoreButton })
        {
            button.Focus();
            Assert.True(button.Focused);

            button.PerformClick();

            Assert.True(row.Focused, button.AccessibleName);

            // Neither is a click: a press dragged off the button, and a right press on it.
            foreach (var up in new[]
                { new MouseEventArgs(MouseButtons.Left, 1, -5, -5, 0), new MouseEventArgs(MouseButtons.Right, 1, 5, 5, 0) })
            {
                button.Focus();
                typeof(Button).GetMethod("OnMouseUp", Private)!.Invoke(button, new object[] { up });
                Assert.True(row.Focused, $"{button.AccessibleName} {up.Button}");
            }
        }
    });

    // Through the real message loop: F10 comes as a system key, which a form can take before the row sees it.
    [Theory]
    [InlineData(WmKeyDown, Keys.Apps, false)]
    [InlineData(WmSysKeyDown, Keys.F10, true)]
    public void MenuKeys_OnAShownForm_OpenTheMenu(int message, Keys key, bool shift) => Sta(() =>
    {
        using var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false,
        };
        var row = Row(Drive(), MountRowStatus.Mounted);
        window.Controls.Add(row);
        window.Show();
        row.Focus();
        var (actions, menus) = Listen(row);

        var state = new byte[256];
        Assert.True(GetKeyboardState(state));
        var pressed = (byte[])state.Clone();
        pressed[(int)Keys.ShiftKey] = (byte)(shift ? 0x80 : 0);
        Assert.True(SetKeyboardState(pressed));
        try
        {
            Assert.True(PostMessage(row.Handle, message, (IntPtr)key, (IntPtr)1));
            Application.DoEvents();
        }
        finally { SetKeyboardState(state); }

        Assert.Single(menus);
        Assert.Empty(actions);
    });

    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetKeyboardState(byte[] state);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void AccessibleName_SaysStatusInWords() => Sta(() =>
    {
        using var row = Row(Drive(), MountRowStatus.Mounted);
        Assert.Equal(AccessibleRole.ListItem, row.AccessibilityObject.Role);
        Assert.Equal("G: gdrive / whole drive, Connected", row.AccessibilityObject.Name);

        row.UpdateStats(0, 2);

        Assert.Equal("G: gdrive / whole drive, Connected, 2 uploads waiting", row.AccessibilityObject.Name);
        Assert.True(row.AccessibilityObject.State.HasFlag(AccessibleStates.Selectable));
        Assert.False(row.AccessibilityObject.State.HasFlag(AccessibleStates.Selected));
        Assert.Equal("Open", row.AccessibilityObject.DefaultAction);
        var (actions, _) = Listen(row);
        row.AccessibilityObject.DoDefaultAction();
        Assert.Equal(new[] { DriveAction.Open }, actions);
    });

    [Fact]
    public void Rebind_ToStopped_DropsUploads() => Sta(() =>
    {
        var mount = Drive();
        using var row = Row(mount, MountRowStatus.Mounted);
        row.UpdateStats(4096, 2);

        row.Bind(mount, MountRowStatus.Detached, remoteLost: false, remote: null);
        Assert.Equal("2 uploads waiting", row.State.Detail); // its rclone may still be uploading

        row.Bind(mount, MountRowStatus.Stopped, remoteLost: false, remote: null);
        Assert.DoesNotContain("upload", row.AccessibleName);
        row.UpdateStats(4096, 2); // a late poll
        Assert.DoesNotContain("upload", row.AccessibleName);

        row.Bind(mount, MountRowStatus.Mounted, remoteLost: false, remote: null);
        Assert.DoesNotContain("upload", row.AccessibleName);
    });

    [Fact]
    public void FreeSpace_IsSaidOnlyWhileMounted() => Sta(() =>
    {
        var mount = Drive();
        using var row = Row(mount, MountRowStatus.Mounted);
        row.UpdateSpace(15L << 30, 11L << 30);
        Assert.Equal("4.0 GB free of 15.0 GB", row.SpaceText);

        row.Bind(mount, MountRowStatus.Stopped, remoteLost: false, remote: null);
        Assert.Equal("", row.SpaceText);
        row.UpdateSpace(15L << 30, 11L << 30); // a late poll
        Assert.Equal("", row.SpaceText);
    });

    [Fact]
    public void NarrowAndLongNames_NeverOverlapButtons() => Sta(() =>
    {
        var name = "US & Canada " + new string('w', 188);
        using var row = new DriveRow { Width = 500 };
        row.Bind(new Mount { RemoteName = name, DriveLetter = "G:" }, MountRowStatus.Mounted, remoteLost: false,
            new RcloneRemote { Name = name, Type = "drive" });
        row.UpdateStats(1e9, 12345);
        row.UpdateSpace(15L << 30, 11L << 30);

        var layout = DriveRow.LayoutText(row.PrimaryButton.Left - 12, row.Height, 18, 16, 120, 130);

        var painted = new[] { layout.Tile, layout.Title, layout.Word, layout.Detail, layout.Space, layout.Bar };
        Assert.All(painted.Where(r => !r.IsEmpty), r => Assert.True(r.Right <= row.PrimaryButton.Left, r.ToString()));
        Assert.True(layout.Title.Width > 0 && layout.Word.Width > 0);
        Assert.True(layout.Space.IsEmpty && layout.Bar.IsEmpty); // no room for it
        Assert.True(row.PrimaryButton.Right <= row.MoreButton.Left && row.MoreButton.Right <= row.Width);
        using var picture = new Bitmap(row.Width, row.Height);
        row.DrawToBitmap(picture, new Rectangle(Point.Empty, row.Size));
    });

    [Fact]
    public void WideRow_ShowsFreeSpace_BetweenTitleAndButtons()
    {
        var layout = DriveRow.LayoutText(700, 62, 18, 16, 80, 130);

        Assert.False(layout.Space.IsEmpty);
        Assert.True(layout.Title.Right < layout.Space.Left && layout.Detail.Right < layout.Space.Left);
        Assert.True(layout.Space.Right <= 700 && layout.Bar.Right <= 700);
        Assert.True(layout.Bar.Top >= layout.Space.Bottom && layout.Bar.Bottom <= 62);
    }

    // Windows text scaling: taller fonts push the lines apart instead of clipping them.
    [Theory]
    [InlineData(18, 16)]
    [InlineData(36, 32)]
    public void Lines_FollowTheFontHeights(int titleLine, int statusLine)
    {
        var height = DriveRow.HeightFor(titleLine, statusLine);

        var layout = DriveRow.LayoutText(700, height, titleLine, statusLine, 80, 0);

        Assert.True(layout.Title.Top >= 0 && layout.Title.Height == titleLine);
        Assert.True(layout.Word.Top >= layout.Title.Bottom && layout.Word.Height == statusLine);
        Assert.True(layout.Word.Bottom <= height);
        Assert.True(layout.Space.IsEmpty);
    }

    private static Mount Drive() => new() { RemoteName = "gdrive", DriveLetter = "G:" };

    private static DriveRow Row(Mount mount, MountRowStatus status)
    {
        var row = new DriveRow { Width = 800 };
        row.Bind(mount, status, remoteLost: false, remote: null);
        return row;
    }

    private static (List<DriveAction> Actions, List<EventArgs> Menus) Listen(DriveRow row)
    {
        var actions = new List<DriveAction>();
        var menus = new List<EventArgs>();
        row.ActionRequested += (_, a) => actions.Add(a);
        row.MenuRequested += (_, e) => menus.Add(e);
        return (actions, menus);
    }

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static bool IsInputKey(DriveRow row, Keys key) =>
        (bool)typeof(DriveRow).GetMethod("IsInputKey", Private)!.Invoke(row, new object[] { key })!;

    private static void Press(DriveRow row, Keys key)
    {
        if ((key & Keys.Modifiers) == 0 && key != Keys.Delete) // Delete reaches any control; the rest must be claimed
            Assert.True(IsInputKey(row, key), $"{key} would be taken by the form");
        typeof(DriveRow).GetMethod("OnKeyDown", Private)!.Invoke(row, new object[] { new KeyEventArgs(key) });
    }

    private static void Mouse(DriveRow row, string method, MouseButtons button) =>
        typeof(DriveRow).GetMethod(method, Private)!.Invoke(row, new object[] { new MouseEventArgs(button, 1, 5, 5, 0) });

    private static void Sta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}

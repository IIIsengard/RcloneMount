using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using RcloneMount.UI;

namespace RcloneMount.Tests;

public class AppIconTests
{
    [Fact]
    public void EmbeddedIcon_Loads()
    {
        Assert.Equal(SystemInformation.IconSize, AppIcon.Get().Size);
    }

    // The tray, side bar and About page draw these.
    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(64)]
    public void ASizedIcon_IsThatFrame_AndCached(int size)
    {
        var icon = AppIcon.Get(size);

        Assert.Equal(new Size(size, size), icon.Size);
        Assert.Same(icon, AppIcon.Get(size));
        AssertDrawing(icon);
    }

    [Fact]
    public void ATitleBar_GetsTheSmallFrame() => UiTextTests.Sta(() =>
    {
        using var form = new Form { Icon = AppIcon.Get() };

        var handle = SendMessage(form.Handle, 0x7F /* WM_GETICON */, 0 /* ICON_SMALL */, 0);

        Assert.NotEqual(IntPtr.Zero, handle);
        using var shown = Icon.FromHandle(handle);
        Assert.Equal(SystemInformation.SmallIconSize, shown.Size);
        AssertDrawing(shown);
    });

    // Halfway down the left edge the small drawing's tile is solid; the large one leaves a margin there.
    private static void AssertDrawing(Icon icon)
    {
        using var frame = icon.ToBitmap();
        var alpha = frame.GetPixel(0, frame.Height / 2).A;
        if (frame.Width <= 24) Assert.Equal(255, alpha);
        else Assert.InRange(alpha, 0, 128);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void IconFrames_AreVioletWithAWhiteCloud()
    {
        using var frame = Frame256();
        Assert.Equal(new Size(256, 256), frame.Size);

        var tile = frame.GetPixel(128, 20);
        Assert.True(tile.B > tile.R && tile.R > tile.G, $"tile is not violet: {tile}");
        Assert.Equal(Color.White.ToArgb(), frame.GetPixel(64, 154).ToArgb());
    }

    // new Icon(stream, 256, 256) returns the 128 px frame, so read the 256 px PNG from the ICO directory.
    private static Bitmap Frame256()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("RcloneMount.app.ico")!;
        using var reader = new BinaryReader(stream);
        stream.Position = 4;
        var count = reader.ReadUInt16();
        for (var i = 0; i < count; i++)
        {
            stream.Position = 6 + 16 * i;
            if (reader.ReadByte() != 0) continue; // width 0 means 256
            stream.Position += 7;
            var length = reader.ReadInt32();
            stream.Position = reader.ReadInt32();
            using var png = new MemoryStream(reader.ReadBytes(length));
            using var decoded = new Bitmap(png);
            return new Bitmap(decoded); // detached from the stream
        }
        throw new InvalidDataException("app.ico has no 256 px frame");
    }
}

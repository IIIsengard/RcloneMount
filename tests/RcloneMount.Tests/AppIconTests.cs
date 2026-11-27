using System.Drawing;
using RcloneMount.UI;

namespace RcloneMount.Tests;

public class AppIconTests
{
    [Fact]
    public void EmbeddedIcon_Loads()
    {
        using var icon = AppIcon.Embedded();

        Assert.Equal(new Size(32, 32), icon.Size);
    }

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

using RcloneMount.UI;
using Xunit;

namespace RcloneMount.Tests;

public class GlyphsTests
{
    [Fact]
    public void Font_IsAWindowsIconFont()
    {
        using var font = Glyphs.Font(10);
        // GDI+ silently falls back to Microsoft Sans Serif for a missing family.
        Assert.Contains(font.Name, new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" });
    }
}

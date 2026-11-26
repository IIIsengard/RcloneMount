using System.Drawing;
using RcloneMount.UI;

namespace RcloneMount.Tests;

public class MountRowLayoutTests
{
    // Line heights and text widths at 96 dpi, grown by the Windows scaling factor. The text column is
    // 243 px with four buttons at the smallest window, and wider with fewer buttons or a larger window.
    public static IEnumerable<object[]> Cases() =>
        from scale in new[] { 1.0, 1.5, 2.0 }
        from textWidth in new[] { 243, 321, 600, 1400 }
        from wraps in new[] { false, true }
        select new object[] { scale, textWidth, wraps };

    [Theory]
    [MemberData(nameof(Cases))]
    public void UploadsRateAndSpace_NeverOverlap(double scale, int textWidth, bool problem)
    {
        int S(int px) => (int)Math.Ceiling(px * scale);
        const int textX = 78;

        var text = MountRow.LayoutText(textX, textX + textWidth, S(18), S(15),
            pendingWidth: S(105), rateWidth: S(75), spaceWidth: S(100), wrapMeta: problem);
        var height = MountRow.HeightFor(S(18), S(15));

        var drawn = new[] { text.Title, text.Pending, text.Rate, text.Meta, text.Space, text.Bar }
            .Where(r => !r.IsEmpty).ToArray();
        for (var i = 0; i < drawn.Length; i++)
        {
            Assert.InRange(drawn[i].Left, textX, textX + textWidth);
            Assert.InRange(drawn[i].Right, textX, textX + textWidth);
            Assert.InRange(drawn[i].Bottom, 1, height);
            for (var j = i + 1; j < drawn.Length; j++)
                Assert.False(drawn[i].IntersectsWith(drawn[j]), $"{drawn[i]} and {drawn[j]}");
        }
        // The pending-upload warning is never dropped, and the title keeps some room.
        Assert.False(text.Pending.IsEmpty);
        Assert.True(text.Title.Width >= 2 * S(18), $"title {text.Title.Width}");
    }

    [Fact]
    public void At100Percent_TheRowKeepsItsHeight_AndShowsAllThree()
    {
        var text = MountRow.LayoutText(78, 78 + 243, 18, 15, 105, 75, 100, wrapMeta: false);

        Assert.Equal(62, MountRow.HeightFor(18, 15));
        Assert.False(text.Space.IsEmpty);
        Assert.False(text.Bar.IsEmpty);
        Assert.Equal(105, text.Pending.Width);
        Assert.False(text.Rate.IsEmpty);
        // 220 px cannot hold title, uploads and rate, so the rate goes first.
        Assert.True(MountRow.LayoutText(78, 78 + 220, 18, 15, 105, 75, 100, false).Rate.IsEmpty);
    }

    [Fact]
    public void WithoutExtras_TheTitleTakesTheWholeWidth()
    {
        var text = MountRow.LayoutText(78, 478, 18, 15, 0, 0, 0, wrapMeta: false);

        Assert.Equal(new Rectangle(78, 10, 400, 20), text.Title);
        Assert.Equal(400, text.Meta.Width);
        Assert.True(text.Pending.IsEmpty && text.Rate.IsEmpty && text.Space.IsEmpty && text.Bar.IsEmpty);
    }
}

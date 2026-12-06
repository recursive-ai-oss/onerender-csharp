using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>The ::slider-track and ::slider-fill parts of meters and ranges, and the author-painted ::slider-thumb (CSS Forms 1).</summary>
public class SliderPartTests
{
    // The widths of the FillRect items whose colour is the dark green the rules below paint (0, 128, 0).
    private static string GreenRects(string body, string style)
    {
        var list = new DisplayList();
        Ix.Page(body, 400, 300, style).Page.Paint(list);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.G > 0.45f && it.Paint.Color.G < 0.55f && it.Paint.Color.R < 0.05f && it.Paint.Color.B < 0.05f)
            {
                sb.Append(Math.Round(it.RootBounds.Width)).Append(' ');
            }
        }

        return sb.ToString().Trim();
    }

    [Fact]
    public void RangeThumbWithNoAppearanceIsPaintedByTheRule()
    {
        // With the input's appearance none the thumb is an ordinary 16 px box.
        Assert.Equal("16", GreenRects("<input type=range style='width:100px'>", "input{appearance:none} ::slider-thumb{background:green}"));
    }

    [Fact]
    public void RangeThumbKeepsTheNativeSizeUnlessItsAppearanceIsOff()
    {
        // A size and background on a thumb whose appearance is still auto leave the input 16 px high; appearance: none on the thumb honors them.
        Assert.Equal("16", GreenRects("<input type=range style='width:100px'>", "input{appearance:none} ::slider-thumb{width:30px;height:30px;background:green}"));
        Assert.Equal("30", GreenRects("<input type=range style='width:100px'>", "input{appearance:none} ::slider-thumb{appearance:none;width:30px;height:30px;background:green}"));
    }

    [Fact]
    public void RangeFillCoversTheTrackUpToTheThumb() =>
        Assert.Equal("50", GreenRects("<input type=range style='width:100px'>", "input{appearance:none} ::slider-fill{background:green}"));
}

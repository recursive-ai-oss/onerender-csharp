using OneRender.Image;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>Fragmentation over the real inline layout: line boxes are the class B break points, orphans and widows count them.</summary>
public sealed class MulticolInlineTests
{
    private static string Dump(string body)
    {
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><style>body{margin:0}</style>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        return page.Fragments.Dump();
    }

    private static int Count(string dump, string needle)
    {
        int n = 0;
        for (int i = dump.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = dump.IndexOf(needle, i + 1, StringComparison.Ordinal))
        {
            n++;
        }

        return n;
    }

    [Fact]
    public void LinesDirectlyInTheContainerAreBalancedIntoColumns()
    {
        string d = Dump("<div style='columns:2;column-gap:0;width:100px'>X<br>X<br>X<br>X</div>");
        Assert.Equal(2, Count(d, "column "));
        Assert.Equal(4, Count(d, "line "));
        Assert.Contains("box div [0, 0, 100 x 36]", d, StringComparison.Ordinal);
    }

    [Fact]
    public void ParagraphsBalanceByLinesAndKeepEveryLineOnce()
    {
        string d = Dump("<div style='columns:2;column-gap:0;width:100px;line-height:10px'><p style='margin:0'>X<br>X<br>X<br>X<br>X<br>X</p></div>");
        Assert.Equal(6, Count(d, "line "));
        Assert.Contains("box div [0, 0, 100 x 30]", d, StringComparison.Ordinal);
    }

    [Fact]
    public void WidowsMoveLinesToTheNextColumn()
    {
        // Five 10px lines in 30px columns: three fit in the first, widows 3 leaves only two lines for the second, so the break comes after two.
        string d = Dump("<div style='columns:2;column-gap:0;width:100px;height:30px;column-fill:auto;line-height:10px;widows:3;orphans:1'><p style='margin:0'>X<br>X<br>X<br>X<br>X</p></div>");
        int c1 = d.IndexOf("column 1", StringComparison.Ordinal);
        Assert.True(c1 > 0);
        Assert.Equal(2, Count(d[..c1], "line "));
        Assert.Equal(3, Count(d[c1..], "line "));
    }

    // A line pushed to the next column makes its grid row taller by the room the break left (CSS Grid 2 section 13).
    [Fact]
    public void AGridRowGrowsForWhatAColumnBreakPushesDown()
    {
        string d = Dump("<div style='columns:2;column-gap:0;column-fill:auto;width:100px;height:100px'><div style='display:grid'><div style='line-height:0'>"
            + "<div style='display:inline-block;width:50px;height:80px'></div><div style='display:inline-block;width:50px;height:100px'></div></div></div></div>");
        Assert.Equal(2, Count(d, "column "));
        int c1 = d.IndexOf("column 1", StringComparison.Ordinal);
        Assert.Contains("box div [0, 0, 50 x 100]", d[c1..], StringComparison.Ordinal);
    }

    // Balanced outer columns are a third of the 300px inside them, so the nested rows are 100px tall (CSS Multi-column 1 section 7).
    [Fact]
    public void NestedColumnsFollowTheHeightOfBalancedOuterColumns()
    {
        string d = Dump("<div style='columns:3;column-gap:0;width:300px;height:200px'><div style='columns:2;column-gap:0;height:300px'><div style='height:600px'></div></div></div>");
        Assert.Contains("column 2 [200, 0, 100 x 100]", d, StringComparison.Ordinal);
        Assert.DoesNotContain("x 200]", d[d.IndexOf("column 0", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    // The 100px line is taller than what balancing the grid alone gives, so the grid is unfolded for the container's height.
    [Fact]
    public void AGridInBalancedColumnsGrowsItsRowForTheFinalColumnHeight()
    {
        string d = Dump("<div style='columns:2;column-gap:0;width:100px;height:100px'><div style='display:grid'><div style='line-height:0'>"
            + "<div style='display:inline-block;width:50px;height:80px'></div><div style='display:inline-block;width:50px;height:100px'></div></div></div></div>");
        Assert.Equal(2, Count(d, "column "));
        int c1 = d.IndexOf("column 1", StringComparison.Ordinal);
        Assert.Contains("box div [0, 0, 50 x 100]", d[c1..], StringComparison.Ordinal);
    }

    // What overflows a block of a set height is balanced with the row before the spanner (CSS Multi-column 1 section 6.1).
    [Fact]
    public void OverflowBeforeASpannerIsBalancedIntoTheRowBeforeIt()
    {
        string d = Dump("<div style='columns:2;column-gap:0;width:100px'><div style='height:0'><div style='height:60px'></div>"
            + "<div style='column-span:all;height:50px'></div></div><div style='height:40px'></div></div>");
        Assert.StartsWith("box html [0, 0, 800 x 100]", d, StringComparison.Ordinal);
        Assert.Contains("column 1 [50, 0, 50 x 30]", d, StringComparison.Ordinal);
    }

    // The margin fills the first column and what is left of it is dropped at the break (CSS Break 3 section 5.2).
    [Fact]
    public void ALeadingMarginLongerThanTheColumnIsTruncatedAtTheBreak()
    {
        string d = Dump("<div style='columns:4;column-gap:0;width:100px;height:100px'><div style='margin-top:200px;height:200px'></div></div>");
        Assert.Contains("column 1 [25, 0, 25 x 100]", d, StringComparison.Ordinal);
        Assert.Contains("column 2 [50, 0, 25 x 100]", d, StringComparison.Ordinal);
    }

    // Positioned content of a nested container continues in the outer columns (CSS Break 3 section 5.1), and the uncut strip
    // does not count as overflow of the page.
    [Fact]
    public void PositionedContentOfNestedColumnsContinuesInTheOuterColumns()
    {
        string d = Dump("<div style='columns:2;column-gap:0;column-fill:auto;width:100px;height:100px'><div style='columns:2;column-gap:0;column-fill:auto'>"
            + "<div style='position:relative;height:200px'><div style='position:absolute;top:0;width:25px;height:800px'></div></div></div></div>");
        Assert.StartsWith("box html [0, 0, 800 x 100]", d, StringComparison.Ordinal);
        int c1 = d.IndexOf("column 1 [50, 0, 50 x 100]", StringComparison.Ordinal);
        Assert.True(c1 > 0, d);
        Assert.Contains("column 2 [0, 0, 25 x 100]", d[c1..], StringComparison.Ordinal);
    }
}
